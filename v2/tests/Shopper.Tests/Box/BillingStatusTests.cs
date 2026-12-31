using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class BillingStatusTests
{
    [Theory]
    [InlineData("pending")]
    [InlineData("failed")]
    public async Task Checking_a_hosted_invoice_reports_the_provider_status_instead_of_saved(string state)
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var id = Guid.CreateVersion7();
        await database.RunAsync(
            $"""
            INSERT INTO invoice(id,org_id,reference,period_start,period_end,stores,terminals,vat,amount,status,checkout_url)
            VALUES ('{id}','{register.Scope.OrgId}','{id}',current_date-30,current_date,1,1,100000,600000,'open','https://checkout.paystack.com/test');
            """
        );
        using var provider = new FakePaystack();
        provider.Answers[$"/transaction/verify/{id}"] = () =>
            (200, $$$"""{"status":true,"data":{"reference":"{{{id}}}","amount":6000,"currency":"GHS","status":"{{{state}}}"}}""");
        await using var box = await Box.StartAsync(database, provider.Address);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("billing", "", "", 0, owner.Token)).Rows, item =>
            item.Id == id.ToString()
        );
        var check = Assert.Single(row.Actions, action => action.Key == "check");
        var refusal = await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit(
                    "billing",
                    "check",
                    Guid.CreateVersion7(),
                    row.Id,
                    row.Version,
                    check.Fields.ToDictionary(field => field.Key, field => field.Value)
                ),
                owner.Token
            )
        );
        Assert.Equal($"PAYMENT_{state.ToUpperInvariant()}", refusal.Code);
        Assert.Contains(state, refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("open", await database.OneAsync($"SELECT status FROM invoice WHERE id='{id}'"));
    }
}
