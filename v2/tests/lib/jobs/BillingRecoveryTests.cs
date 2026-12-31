using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class BillingRecoveryTests
{
    [Fact]
    public async Task Hosted_invoice_check_recovers_a_lost_callback_only_for_the_exact_original_amount()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var id = Guid.CreateVersion7();
        await database.RunAsync(
            $"""
            INSERT INTO subscription(org_id,billing_day,next_invoice_on) VALUES ('{register.Scope.OrgId}',1,current_date+1);
            INSERT INTO invoice(id,org_id,reference,period_start,period_end,stores,terminals,vat,amount,status,checkout_url)
            VALUES ('{id}','{register.Scope.OrgId}','{id}',current_date-30,current_date,1,1,100000,600000,'open','https://checkout.paystack.com/test');
            """
        );
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(database, provider.Address);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        async Task Check()
        {
            var row = Assert.Single((await client.DeskAsync("billing", "", "", 0, owner.Token)).Rows, item =>
                item.Id == id.ToString()
            );
            var action = Assert.Single(row.Actions, item => item.Key == "check");
            await client.SubmitAsync(
                new DeskEdit(
                    "billing",
                    "check",
                    Guid.CreateVersion7(),
                    row.Id,
                    row.Version,
                    action.Fields.ToDictionary(field => field.Key, field => field.Value)
                ),
                owner.Token
            );
        }
        HostedCheckout.Verify(provider, id.ToString(), 10);
        Assert.Equal("PAYMENT_PENDING", (await Assert.ThrowsAsync<ServerRefused>(Check)).Code);
        Assert.Equal("open", await database.OneAsync($"SELECT status FROM invoice WHERE id='{id}'"));
        HostedCheckout.Verify(provider, id.ToString(), 6000);
        await Check();
        Assert.Equal("paid", await database.OneAsync($"SELECT status FROM invoice WHERE id='{id}'"));
        Assert.Equal(2, provider.Asked.Count(call => call.Path == $"/transaction/verify/{id}"));
        Assert.Equal("1", await database.OneAsync($"SELECT count(*) FROM payment_event WHERE reference='{id}'"));
    }

    [Fact]
    public async Task Startup_leaves_a_due_period_with_an_active_v1_owner_untouched()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var key = $"billing-{register.Scope.OrgId}-{day:yyyy-MM-dd}";
        await database.RunAsync(
            $"""
            INSERT INTO subscription(org_id,billing_day,next_invoice_on) VALUES ('{register.Scope.OrgId}',least(28,extract(day from current_date)::int),current_date);
            INSERT INTO workflow_run(org_id,instance_id,business_key,type,current_step,status)
            VALUES ('{register.Scope.OrgId}','{key}','{key}','billing','reminder','waiting');
            """
        );
        await using var box = await Box.StartAsync(database);
        await box.KillAsync();
        await box.StartAsync();
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM invoice"));
        Assert.Equal(
            "v1|reminder|waiting",
            await database.OneAsync(
                $"SELECT concat_ws('|',coalesce(engine,'v1'),current_step,status) FROM workflow_run WHERE instance_id='{key}'"
            )
        );
    }
}
