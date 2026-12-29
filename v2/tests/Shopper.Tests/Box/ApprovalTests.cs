using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shopper.Application.Refunds;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>T09: a cashier asks a manager who is elsewhere, and the wait has one owner through a power cut.</summary>
public sealed class ApprovalTests
{
    private const string Step = "SELECT current_step || '|' || status FROM workflow_run WHERE type = 'approval'";
    private const string Decided = "SELECT count(*) FROM audit_log WHERE command = 'approval.decided'";

    [Fact]
    public async Task An_approval_asked_for_before_a_power_cut_is_answered_once_and_pays_back_once()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var receipt = (await till.SellAsync(await till.ReadyAsync(), "6034000120024", 700_000)).Receipt!;
        await till.Till.SyncOnceAsync();
        var efua = await register.SignInAsync(shop, database, "Efua Mensah", "1234");
        await using var db = await database.Source.OpenConnectionAsync();
        var sold = (await RefundLookup.ByIdAsync(db, register.Scope.OrgId, register.Scope.StoreId, receipt.SaleId, default))!;
        var first = Refund(sold, register, efua);
        var ask = new ApprovalAsk(
            "refund",
            first.Refund.Totals.Gross,
            "Wrong size",
            receipt.SaleId,
            receipt.Header.ReceiptNumber,
            Guid.CreateVersion7()
        );

        var asked = await ReadAsync(await box.SendAsync(HttpMethod.Post, "/api/approvals", ask, register, efua.Token));
        Assert.Equal((ask.Id, "pending"), (asked.Id, asked.Status));
        await WaitingAsync(database, box);
        await box.KillAsync();
        await box.StartAsync();
        // The answer to the first request was lost, so the till asks again: still one request.
        Assert.Equal(asked, await ReadAsync(await box.SendAsync(HttpMethod.Post, "/api/approvals", ask, register, efua.Token)));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM approval_request"));

        using var ama = await ManagerAsync(box, "ama@makola.test", "makola-owner");
        using var yaw = await ManagerAsync(box, "yaw@makola.test", "makola-manager");
        Assert.Contains(ask.Id.ToString()!, await yaw.ReadAsync("/approvals"));
        var answers = await Task.WhenAll(
            ama.PostAsync($"/approvals/{ask.Id}/decision", new { decision = "approved" }),
            yaw.PostAsync($"/approvals/{ask.Id}/decision", new { decision = "approved" })
        );
        Assert.Single(answers, a => a.Contains("\"status\":\"approved\""));
        Assert.Single(answers, a => a.Contains("\"code\":\"CONFLICT\""));
        await Until.TrueAsync(async () => await database.OneAsync(Step) == "closed|completed", () => box.Log, 45);
        Assert.Equal("1", await database.OneAsync(Decided));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'approval.expired'"));
        Assert.DoesNotContain(ask.Id.ToString()!, await yaw.ReadAsync("/approvals"));

        var told = await ReadAsync(await box.SendAsync(HttpMethod.Get, $"/api/approvals/{ask.Id}", null, register, efua.Token));
        Assert.Equal("approved", told.Status);
        var approved = Under(first, told);
        Assert.NotNull((await UploadAsync(approved)).Accepted);
        Assert.NotNull((await UploadAsync(approved)).Accepted);
        Assert.Equal("APPROVAL", (await UploadAsync(Under(Refund(sold, register, efua), told))).Rejected!.Code);
        Assert.Equal(
            $"{first.Refund.Id}|{told.DecidedBy}",
            await database.OneAsync("SELECT concat_ws('|', id, approver_id) FROM refund")
        );
        Assert.Equal(first.Refund.Id.ToString(), await database.OneAsync("SELECT consumed_by FROM approval_request"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM journal_entry WHERE source = 'refund'"));

        async Task<RefundReply> UploadAsync(RefundEvent refund)
        {
            var document = JsonSerializer.SerializeToElement(refund, DomainJson.Default.RefundEvent);
            var upload = new RefundUpload(Guid.CreateVersion7(), efua.Token, document);
            var answer = await box.SendAsync(HttpMethod.Post, "/api/sync/refunds", upload, register);
            return (await answer.Content.ReadFromJsonAsync(ContractsJson.Default.RefundReply))!;
        }
    }

    [Fact]
    public async Task A_request_nobody_answers_expires_once_even_when_its_moment_passes_in_a_power_cut()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var efua = await register.SignInAsync(shop, database, "Efua Mensah", "1234");
        // Managers have ten minutes. Here the row itself is given four seconds, and the box under test is unchanged.
        await database.RunAsync(
            """
            CREATE FUNCTION soon() RETURNS trigger LANGUAGE plpgsql AS
              $$ BEGIN NEW.expires_at := now() + interval '4 seconds'; RETURN NEW; END $$;
            CREATE TRIGGER soon BEFORE INSERT ON approval_request FOR EACH ROW EXECUTE FUNCTION soon();
            """
        );
        await using var box = await Box.StartAsync(database);
        var ask = new ApprovalAsk("discount", 12_000, "Loyal customer", Id: Guid.CreateVersion7());
        await ReadAsync(await box.SendAsync(HttpMethod.Post, "/api/approvals", ask, register, efua.Token));
        await WaitingAsync(database, box);
        await box.KillAsync();
        await Task.Delay(4_000);
        Assert.Equal("pending", await database.OneAsync("SELECT status FROM approval_request"));
        await box.StartAsync();

        await Until.TrueAsync(async () => await database.OneAsync(Step) == "closed|completed", () => box.Log, 45);
        Assert.Equal("expired", await database.OneAsync("SELECT status FROM approval_request"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'approval.expired'"));
        var told = await box.SendAsync(HttpMethod.Get, $"/api/approvals/{ask.Id}", null, register, efua.Token);
        Assert.Equal("expired", (await ReadAsync(told)).Status);
        using var ama = await ManagerAsync(box, "ama@makola.test", "makola-owner");
        Assert.Contains("CONFLICT", await ama.PostAsync($"/approvals/{ask.Id}/decision", new { decision = "approved" }));
        Assert.Equal("0", await database.OneAsync(Decided));
    }

    /// <summary>Long enough for the wait itself to be stored. Killed sooner it resumes once the lease runs out.</summary>
    private static async Task WaitingAsync(Database database, Box box)
    {
        await Until.TrueAsync(
            async () => (await database.RowsAsync(Step)).SingleOrDefault() == "requested|waiting",
            () => box.Log
        );
        await Task.Delay(1_000);
    }

    private static async Task<ApprovalView> ReadAsync(HttpResponseMessage answer)
    {
        Assert.True(answer.IsSuccessStatusCode, $"{answer.StatusCode}: {await answer.Content.ReadAsStringAsync()}");
        return (await answer.Content.ReadFromJsonAsync(ContractsJson.Default.ApprovalView))!;
    }

    private static async Task<Browser> ManagerAsync(Box box, string email, string password)
    {
        var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email, password });
        return browser;
    }

    private static RefundEvent Under(RefundEvent refund, ApprovalView given) =>
        refund with
        {
            Refund = refund.Refund with { ApprovalId = given.Id, ApproverId = given.DecidedBy },
        };

    private static RefundEvent Refund(SoldSale sold, DemoRegister register, LoginResponse cashier)
    {
        var (at, line) = (register.Scope, sold.Sale.Lines.Single());
        var now = IsoTime.Truncate(DateTimeOffset.UtcNow);
        var id = Guid.CreateVersion7();
        var stamp = new RefundStamp(
            id,
            at.OrgId,
            at.DeviceId,
            at.StoreId,
            at.BranchId,
            cashier.UserId,
            cashier.Id,
            "test",
            now,
            0,
            null
        );
        var cash = new RefundTender(TenderKinds.Cash);
        return RefundBuilder.Build(sold, [new(line.Id, 1_000)], cash, "Wrong size", null, stamp, Settlement.RoundToTenPesewas);
    }
}
