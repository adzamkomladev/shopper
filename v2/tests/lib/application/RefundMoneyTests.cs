using System.Text.Json;
using Shopper.Application.Customers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>What a refund hands back, whichever way the goods come in and whatever happened to the account meanwhile.</summary>
public sealed class RefundMoneyTests : RefundShop
{
    /// <summary>1.25 returned in two halves pays 0.60, then 0.70. v1 refused the second as rounded by too much.</summary>
    [Fact]
    public async Task The_second_half_of_a_cash_refund_may_round_by_more_than_five_pesewas()
    {
        var sale = Accounts.Sales.Single(s => s.Sale.Totals.Gross == 12_500).Sale;
        var paid = new List<long>();
        for (var half = 0; half < 2; half++)
        {
            var refund = Build(await SoldAsync(sale.Id), sale.Lines[0].Id, 500, new RefundTender(TenderKinds.Cash));
            await AcceptAsync(refund);
            paid.Add(refund.Refund.Total);
        }

        Assert.Equal([6_000, 7_000], paid);
        Assert.Equal(sale.Total, paid.Sum());
        var sold = await SoldAsync(sale.Id);
        Assert.False(sold.Returnable(sale.Lines[0]));
        Assert.Equal((12_500, 0), (sold.CashRefunded, sold.Left(sale.Lines[0])));
    }

    /// <summary>The box lost this refund to an older backup. The wallet was paid before that, so nobody pays it again.</summary>
    [Fact]
    public async Task A_refund_sent_again_after_a_restore_is_left_for_a_person_to_check()
    {
        var sale = Accounts.Sales.Single(s => s.Sale.Tenders.Any(t => t.Kind == TenderKinds.Momo)).Sale;
        var refund = Build(await SoldAsync(sale.Id), sale.Lines[0].Id, 500, new RefundTender(TenderKinds.Momo, "0241234567"));
        var staged = Shop.Outbox.Jobs.Count;
        await new Application.Refunds.RefundAcceptance(Shop.Commands).AcceptAsync(
            Accounts.Register,
            refund,
            Accounts.Proof,
            default,
            restored: true
        );
        Assert.Equal("manual", await Database.OneAsync("SELECT status FROM payment_refund"));
        Assert.DoesNotContain(Shop.Outbox.Jobs.Skip(staged), j => j is Persistence.Commands.MomoRefundMoved);
    }

    [Fact]
    public async Task Nothing_is_sent_to_a_wallet_for_a_sale_paid_in_cash()
    {
        var sale = Accounts.Sales.Single(s => s.Sale.Totals.Gross == 12_500).Sale;
        // A till is told so while it is typed. One that sends it anyway is refused.
        var momo = new RefundTender(TenderKinds.Momo, "0241234567");
        var sold = await SoldAsync(sale.Id);
        Assert.Throws<RuleException>(() => Build(sold, sale.Lines[0].Id, 500, momo));
        var cash = Build(sold, sale.Lines[0].Id, 500, new RefundTender(TenderKinds.Cash));
        var refund = cash with
        {
            Refund = cash.Refund with { Tender = momo, CashRounding = 0, Total = cash.Refund.Totals.Gross },
        };
        Assert.Equal("REFUND_EXCEEDS_TENDER", await RefusalAsync(refund));
        Assert.Equal("0", await Database.OneAsync("SELECT count(*) FROM refund"));
    }

    [Fact]
    public async Task Points_that_already_lapsed_are_not_taken_back_again()
    {
        await Database.RunAsync("UPDATE org SET loyalty_expiry_days = 1, credit_interest_bps = 0");
        var upkeep = new AccountUpkeep(Shop.Commands, Database.Source);
        var context = new CommandContext(Accounts.Register.OrgId, "test");
        await upkeep.PostDueAsync(context, Accounts.Business, DateTimeOffset.UtcNow.AddYears(2), default);
        const string Points = "SELECT sum(points) FROM loyalty_entry WHERE customer_id = ";
        var before = await Database.OneAsync($"{Points}'{Accounts.Business}'");

        await AcceptAsync(Recorded(0));

        Assert.Equal(before, await Database.OneAsync($"{Points}'{Accounts.Business}'"));
        // The entry's own books still balance.
        Assert.Equal("0", await Database.OneAsync("SELECT sum(amount) FROM journal_line"));
    }

    /// <summary>v1 tills could ask a manager elsewhere. What was approved then still uploads, once.</summary>
    [Fact]
    public async Task A_refund_approved_from_elsewhere_uses_its_approval_once()
    {
        await Database.GrantAsync("refund.approve");
        var (first, second) = (Recorded(3), Recorded(4));
        var approval = await ApprovedElsewhere.AddAsync(
            Database,
            Accounts.Register,
            Accounts.CashierId,
            "refund",
            first.Refund.Totals.Gross,
            first.Refund.OriginalSaleId
        );
        RefundEvent With(RefundEvent refund) =>
            refund with
            {
                Refund = refund.Refund with { ApprovalId = approval, ApproverId = Accounts.CashierId },
            };

        Assert.Equal("APPROVAL", await RefusalAsync(With(Recorded(5))));
        Assert.Equal("APPROVAL", await RefusalAsync(With(first) with { Refund = With(first).Refund with { ApproverId = null } }));
        await AcceptAsync(With(first));
        await AcceptAsync(With(first));
        Assert.Equal("APPROVAL", await RefusalAsync(With(second)));
        Assert.Equal(
            first.Refund.Id.ToString(),
            await Database.OneAsync($"SELECT consumed_by FROM approval_request WHERE id = '{approval}'")
        );
    }

    [Fact]
    public void A_document_without_its_contents_is_refused_like_any_other_bad_one()
    {
        static JsonElement Read(string json) => JsonSerializer.Deserialize<JsonElement>(json);
        var refund = Read("""{"v":1,"type":"refund.recorded"}""");
        var sale = Read("""{"v":5,"type":"sale.recorded","sale":{"lines":[null]}}""");
        var whole = JsonSerializer.SerializeToNode(Accounts.Sales.First(), DomainJson.Default.SaleEvent)!;
        Assert.Equal("INVALID_EVENT", Assert.Throws<RuleException>(() => RefundEvents.Decode(refund)).Code);
        Assert.Equal("INVALID_EVENT", Assert.Throws<RuleException>(() => SaleEvents.Decode(sale)).Code);
        foreach (var list in (string[])["lines", "tenders"])
        {
            var holed = whole.DeepClone();
            holed["sale"]![list]![0] = null;
            Assert.Equal("INVALID_EVENT", Assert.Throws<RuleException>(() => SaleEvents.Decode(Read(holed.ToJsonString()))).Code);
        }
        var returned = Accounts.Refunds.First().GetRawText();
        var gap = System.Text.Json.Nodes.JsonNode.Parse(returned)!;
        gap["refund"]!["lines"]![0] = null;
        Assert.Equal("INVALID_EVENT", Assert.Throws<RuleException>(() => RefundEvents.Decode(Read(gap.ToJsonString()))).Code);
    }

    /// <summary>A v1 till takes an answer that names both outcomes for no answer, and sends the refund for ever.</summary>
    [Fact]
    public void An_answer_about_a_refund_names_one_outcome()
    {
        var accepted = new RefundReply(Guid.NewGuid(), new AcceptedRefund(Guid.NewGuid(), DateTimeOffset.UtcNow, 100));
        Assert.DoesNotContain("rejected", JsonSerializer.Serialize(accepted, ContractsJson.Default.RefundReply));
    }
}
