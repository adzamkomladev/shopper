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

public sealed class ApprovalScopeTests
{
    private const string Decided = "SELECT count(*) FROM audit_log WHERE command = 'approval.decided'";

    [Fact]
    public async Task Only_the_register_that_asked_and_a_manager_of_its_branch_can_see_or_answer()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var other = await TestTill.EnrolAsync(box, database, shop);
        var efua = await register.SignInAsync(shop, database, "Efua Mensah", "1234");
        var ask = new ApprovalAsk("discount", 12_000, "Dented tin", Id: Guid.CreateVersion7());
        const string Path = "/api/approvals";
        Assert.Equal(HttpStatusCode.Unauthorized, (await box.SendAsync(HttpMethod.Post, Path, ask, null, efua.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await box.SendAsync(HttpMethod.Post, Path, ask, register)).StatusCode);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM approval_request"));
        await ReadAsync(await box.SendAsync(HttpMethod.Post, Path, ask, register, efua.Token));

        // The same row as if another register had asked.
        var one = $"{Path}/{ask.Id}";
        Assert.Equal(HttpStatusCode.Unauthorized, (await box.SendAsync(HttpMethod.Get, one, null, register)).StatusCode);
        await database.RunAsync("UPDATE approval_request SET device_id = (SELECT id FROM device WHERE name = 'Till 2')");
        Assert.Equal(HttpStatusCode.NotFound, (await box.SendAsync(HttpMethod.Get, one, null, register, efua.Token)).StatusCode);

        var approve = new { decision = "approved" };
        var decision = $"/approvals/{ask.Id}/decision";
        using var stranger = new Browser(box.Address);
        Assert.NotEqual(HttpStatusCode.OK, await stranger.StatusAsync("/approvals"));
        await stranger.PostAsync(decision, approve);
        using var cashier = await ManagerAsync(box, "efua@makola.test", "makola-cashier");
        Assert.Equal(HttpStatusCode.Forbidden, await cashier.StatusAsync("/approvals"));
        Assert.Equal(HttpStatusCode.Forbidden, await cashier.StatusAsync("/manage/approvals"));
        await cashier.PostAsync($"/manage/approvals/{ask.Id}", approve);
        Assert.Equal(HttpStatusCode.Forbidden, await cashier.StatusAsync($"/approvals/{ask.Id}"));
        await cashier.PostAsync(decision, approve);

        using var yaw = await ManagerAsync(box, "yaw@makola.test", "makola-manager");
        await yaw.PostAsync(decision, approve, forged: true);
        await yaw.PostAsync($"/manage/approvals/{ask.Id}", approve, forged: true);
        Assert.Contains(ask.Id.ToString()!, await yaw.ReadAsync("/manage/approvals"));
        Assert.Equal(HttpStatusCode.OK, await yaw.StatusAsync($"/approvals/{ask.Id}"));
        // Yaw now works at another branch only.
        await database.RunAsync(
            """
            INSERT INTO branch (org_id, store_id, name, code) SELECT org_id, store_id, 'Kaneshie', 'BR02' FROM branch;
            INSERT INTO member_branch (org_id, member_id, branch_id)
            SELECT m.org_id, m.id, b.id FROM member m JOIN "user" u ON u.id = m.user_id, branch b
            WHERE u.name = 'Yaw Boateng' AND b.name = 'Kaneshie';
            """
        );
        Assert.DoesNotContain(ask.Id.ToString()!, await yaw.ReadAsync("/approvals"));
        Assert.DoesNotContain(ask.Id.ToString()!, await yaw.ReadAsync("/manage/approvals"));
        await yaw.PostAsync($"/manage/approvals/{ask.Id}", approve);
        Assert.Equal(HttpStatusCode.NotFound, await yaw.StatusAsync($"/approvals/{ask.Id}"));
        Assert.Contains("NOT_FOUND", await yaw.PostAsync(decision, approve));
        Assert.Equal("pending", await database.OneAsync("SELECT status FROM approval_request"));
        Assert.Equal("0", await database.OneAsync(Decided));
    }

    [Fact]
    public async Task A_cashier_who_may_only_ask_for_refunds_reads_the_answer_while_signed_in()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var receipt = (await till.SellAsync(await till.ReadyAsync(), WebCounter.Milo, 700_000)).Receipt!;
        await till.Till.SyncOnceAsync();
        await database.RevokeAsync("sale.create");
        var efua = await register.SignInAsync(shop, database, "Efua Mensah", "1234");
        var ask = new ApprovalAsk("refund", 10_000, "Dented tin", receipt.SaleId, Id: Guid.CreateVersion7());
        await ReadAsync(await box.SendAsync(HttpMethod.Post, "/api/approvals", ask, register, efua.Token));
        var one = $"/api/approvals/{ask.Id}";
        var seen = await ReadAsync(await box.SendAsync(HttpMethod.Get, one, null, register, efua.Token));
        Assert.Equal((ask.Id!.Value, "pending"), (seen.Id, seen.Status));

        await database.RevokeAsync("refund.request");
        var withdrawn = await box.SendAsync(HttpMethod.Get, one, null, register, efua.Token);
        Assert.Equal(HttpStatusCode.Forbidden, withdrawn.StatusCode);

        await database.RunAsync("UPDATE cashier_session SET revoked_at = now()");
        var ended = await box.SendAsync(HttpMethod.Get, one, null, register, efua.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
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
}
