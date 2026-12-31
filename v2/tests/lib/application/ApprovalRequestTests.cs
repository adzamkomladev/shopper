using Shopper.Application.Access;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>What a cashier may ask a manager elsewhere, and who may answer.</summary>
public sealed class ApprovalRequestTests : IAsyncLifetime
{
    private static readonly Guid Cashier = Golden.Id("cashierId");
    private static readonly Guid Manager = Guid.CreateVersion7();
    private static readonly ApprovalAnswer Approve = new("approved");

    private Database _database = null!;
    private Shop _shop = null!;

    private ApprovalRequests Approvals => new(_shop.Commands);
    private static CommandContext Asking => Shop.Register.Context("test") with { ActorId = Cashier };

    public async ValueTask InitializeAsync()
    {
        _database = await Database.BeforeTradingAsync();
        _shop = new Shop(_database);
        await _database.GrantAsync("refund.approve");
        await _database.GrantAsync("sale.discount");
        await _database.RunAsync(
            $"""
            INSERT INTO "user" (id, org_id, email, name) VALUES ('{Manager}', '{Shop.Register.OrgId}', 'm@shop.test', 'Manager');
            INSERT INTO member (org_id, organization_id, user_id, role_id)
            SELECT org_id, organization_id, '{Manager}', role_id FROM member WHERE user_id = '{Cashier}';
            """
        );
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    /// <summary>The cashier may not discount. The sale waits for the answer, and one answer covers one sale.</summary>
    [Fact]
    public async Task An_approved_discount_lets_one_sale_through()
    {
        await _database.RunAsync("UPDATE cashier_session SET permissions = permissions - 'sale.discount'");
        var recorded = SaleEvents.Decode(Golden.Sales.Single(s => s.Name == "line discount").Event);
        var asked = await AskAsync(Discount(recorded.Sale.Lines.Sum(l => l.Discount)));
        Assert.Equal("runwick", await _database.OneAsync($"SELECT engine FROM workflow_run WHERE instance_id='{asked.Id}'"));
        var sale = recorded with { Sale = recorded.Sale with { DiscountApprovalId = asked.Id } };
        Assert.Equal("APPROVAL", await RefusedAsync(() => _shop.AcceptAsync(sale)));

        var said = await AnswerAsync(asked.Id, Approve);
        Assert.Equal(("approved", Manager), (said.Status, said.DecidedBy));
        await _shop.AcceptAsync(sale);
        await _shop.AcceptAsync(sale);
        var id = Guid.CreateVersion7();
        var second = sale with { Sale = sale.Sale with { Id = id, LocalId = id } };
        Assert.Equal("APPROVAL", await RefusedAsync(() => _shop.AcceptAsync(second)));
        Assert.Equal("1", await _database.OneAsync("SELECT count(*) FROM sale"));
        Assert.Equal(
            Manager.ToString(),
            await _database.OneAsync(
                "SELECT approver_id FROM audit_log WHERE command = 'sale.accept' ORDER BY chain_seq DESC LIMIT 1"
            )
        );
    }

    [Fact]
    public async Task The_next_cashier_on_the_same_till_cannot_spend_the_first_cashiers_approval()
    {
        var recorded = SaleEvents.Decode(Golden.Sales.Single(s => s.Name == "line discount").Event);
        var request = await Approvals.RequestAsync(
            Asking with
            {
                ActorId = Manager,
            },
            Discount(recorded.Sale.Lines.Sum(l => l.Discount)),
            default
        );
        await AnswerAsync(request.Id, Approve, Cashier);
        var sale = recorded with { Sale = recorded.Sale with { DiscountApprovalId = request.Id } };
        Assert.Equal("APPROVAL", await RefusedAsync(() => _shop.AcceptAsync(sale)));
        Assert.Equal("0", await _database.OneAsync("SELECT count(*) FROM approval_request WHERE consumed_by IS NOT NULL"));
    }

    [Fact]
    public async Task An_answer_sent_again_is_the_same_answer_and_another_one_is_refused()
    {
        var asked = await AskAsync(Discount(12_000));
        var no = new ApprovalAnswer("declined", " Not for this ");
        var said = await AnswerAsync(asked.Id, no);
        Assert.Equal(("declined", "Not for this"), (said.Status, said.DeclineReason));
        Assert.Equal(said, await AnswerAsync(asked.Id, no));
        Assert.Equal("CONFLICT", await RefusedAsync(() => AnswerAsync(asked.Id, Approve)));
        Assert.Equal(["approval.requested", "approval.decided"], await AuditsAsync());
        Assert.Single(_shop.Outbox.Jobs.OfType<ApprovalMoved>(), j => j.Decided);
    }

    [Fact]
    public async Task Asking_again_is_one_request_and_its_id_cannot_be_used_for_something_else()
    {
        var ask = Discount(12_000);
        Assert.Equal(await AskAsync(ask), await AskAsync(ask));
        Assert.Equal("CONFLICT", await RefusedAsync(() => AskAsync(ask with { Amount = 13_000 })));
        var other = Asking with { ActorId = Manager };
        Assert.Equal("CONFLICT", await RefusedAsync(() => Approvals.RequestAsync(other, ask, default)));
        Assert.Equal(["approval.requested"], await AuditsAsync());
    }

    [Fact]
    public async Task A_request_cannot_reuse_a_key_still_owned_by_the_previous_worker()
    {
        var ask = Discount(12_000);
        await _database.RunAsync(
            $"""
            INSERT INTO workflow_run (org_id, instance_id, business_key, type, current_step, status)
            VALUES ('{Shop.Register.OrgId}','{ask.Id}','{ask.Id}','approval','legacy','waiting')
            """
        );
        Assert.Equal("workflow_exists", await RefusedAsync(() => AskAsync(ask)));
        Assert.Empty(await AuditsAsync());
        Assert.Empty(_shop.Outbox.Jobs.OfType<ApprovalMoved>());
        Assert.Equal("0", await _database.OneAsync("SELECT count(*) FROM approval_request"));
    }

    [Fact]
    public async Task Nobody_answers_their_own_request_or_one_their_role_or_branch_does_not_cover()
    {
        var asked = await AskAsync(Discount(12_000));
        Assert.Equal("CONFLICT", await RefusedAsync(() => AnswerAsync(asked.Id, Approve, Cashier)));
        Assert.Equal("NOT_FOUND", await RefusedAsync(() => AnswerAsync(Guid.CreateVersion7(), Approve)));
        await _database.RevokeAsync("sale.discount");
        // Someone who approves refunds only does not learn of a discount.
        Assert.Equal("NOT_FOUND", await RefusedAsync(() => AnswerAsync(asked.Id, Approve)));
        await _database.RevokeAsync("refund.approve");
        Assert.Equal("FORBIDDEN", await RefusedAsync(() => AnswerAsync(asked.Id, Approve)));
        Assert.Equal(["approval.requested"], await AuditsAsync());
    }

    /// <summary>The moment itself ends it, though the workflow that records it is late.</summary>
    [Fact]
    public async Task An_answer_after_the_ten_minutes_is_refused_before_the_workflow_says_so()
    {
        var asked = await AskAsync(Discount(12_000));
        Assert.InRange(asked.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(9), DateTimeOffset.UtcNow.AddMinutes(10));
        await _database.RunAsync("UPDATE approval_request SET expires_at = now() - interval '1 second'");
        Assert.Equal("CONFLICT", await RefusedAsync(() => AnswerAsync(asked.Id, Approve)));
        var context = new CommandContext(Shop.Register.OrgId, "test");
        Assert.Equal("expired", await Approvals.CloseAsync(context, asked.Id, default));
        Assert.Equal("expired", await Approvals.CloseAsync(context, asked.Id, default));
        Assert.Equal(["approval.requested", "approval.expired"], await AuditsAsync());
    }

    [Theory]
    [InlineData("void", 12_000, "Why", true)]
    [InlineData("refund", 12_000, "Why", false)]
    [InlineData("discount", 0, "Why", true)]
    [InlineData("discount", 12_000, "  ", true)]
    public async Task A_request_that_says_too_little_is_refused(string kind, long amount, string reason, bool sale)
    {
        var ask = new ApprovalAsk(kind, amount, reason, sale ? Guid.CreateVersion7() : null);
        Assert.Equal("MALFORMED", await RefusedAsync(() => AskAsync(ask)));
        Assert.Equal("0", await _database.OneAsync("SELECT count(*) FROM approval_request"));
    }

    private static ApprovalAsk Discount(long amount) => new("discount", amount, "Dented tin", Id: Guid.CreateVersion7());

    private Task<ApprovalView> AskAsync(ApprovalAsk ask) => Approvals.RequestAsync(Asking, ask, default);

    private Task<ApprovalView> AnswerAsync(Guid id, ApprovalAnswer answer, Guid? by = null) =>
        Approvals.DecideAsync(new CommandContext(Shop.Register.OrgId, "test") { ActorId = by ?? Manager }, id, answer, default);

    private Task<List<string>> AuditsAsync() =>
        _database.RowsAsync("SELECT command FROM audit_log WHERE command LIKE 'approval.%' ORDER BY chain_seq");

    private static async Task<string> RefusedAsync(Func<Task> attempt) => (await Assert.ThrowsAsync<RuleException>(attempt)).Code;
}
