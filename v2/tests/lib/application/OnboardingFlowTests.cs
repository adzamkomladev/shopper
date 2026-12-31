using Shopper.Application.Verification;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>One durable run from signup to a shop's first sale, or to the day it is given up.</summary>
public sealed class OnboardingFlowTests
{
    [Fact]
    public async Task A_signup_nobody_confirms_is_abandoned_once()
    {
        await using var shop = await IdentityShop.OpenAsync();
        var id = await shop.SignUpAsync("2 seconds");
        var context = new CommandContext(id, "test");
        await shop.StartAsync<SignupFlow>(id, context);
        await shop.StartAsync<SignupFlow>(id, context);

        await shop.RunEndsAsync($"onboarding-{id}", "registration_workflow_run");

        Assert.Equal(1, await shop.AuditedAsync("onboarding.registration.abandon", "registration_audit_log"));
        Assert.Equal(0, await shop.AuditedAsync("onboarding.start"));
    }

    [Fact]
    public async Task A_provisioned_shop_that_already_sells_becomes_trading_after_a_restart()
    {
        await using var shop = await IdentityShop.OpenAsync();
        await shop.SignUpAsync("1 hour", shop.Org);
        await new Shop(shop.Database).AcceptAsync(Accounts.Sales.First(), Accounts.Register, Accounts.Proof);
        await shop.StartAsync<SignupFlow>(shop.Org);
        await shop.WaitsAsync(Instance(shop), "registration_workflow_run");
        await shop.RestartAsync(() =>
            shop.Database.RunAsync(
                $"""
                UPDATE registration_request SET verified_at = now(), completed_at = now() WHERE id = '{shop.Org}';
                INSERT INTO onboarding (org_id) VALUES ('{shop.Org}') ON CONFLICT DO NOTHING;
                """
            )
        );
        Assert.True(await shop.WakeAsync<SignupFlow>(shop.Org));

        await shop.RunEndsAsync(Instance(shop));

        Assert.Equal(1, await shop.AuditedAsync("onboarding.registration.provisioned", "registration_audit_log"));
        Assert.Equal(1, await shop.AuditedAsync("onboarding.start"));
        Assert.Equal(1, await shop.AuditedAsync("onboarding.trading"));
        Assert.Equal("trading", await shop.Database.OneAsync("SELECT status FROM onboarding"));
        Assert.Equal(
            "True",
            await shop.Database.OneAsync("SELECT first_sale_at = (SELECT min(occurred_at) FROM sale) FROM onboarding")
        );
    }

    [Fact]
    public async Task A_shop_without_a_sale_is_given_up_after_a_month_and_keeps_its_status()
    {
        await using var shop = await IdentityShop.OpenAsync();
        // The run reads sales by shop, so a shop of its own has none.
        var id = await shop.SignUpAsync("1 hour");
        await shop.Database.RunAsync(
            $"""
            INSERT INTO org (id, name, slug) VALUES ('{id}', 'New shop', 'new-shop');
            INSERT INTO onboarding (org_id, created_at) VALUES ('{id}', now() - interval '30 days' + interval '3 seconds');
            UPDATE registration_request SET completed_at = now() WHERE id = '{id}';
            """
        );
        await shop.StartAsync<SignupFlow>(id, new CommandContext(id, "test"));

        await shop.RunEndsAsync($"onboarding-{id}");

        Assert.Equal("setup", await shop.Database.OneAsync($"SELECT status FROM onboarding WHERE org_id = '{id}'"));
        Assert.Equal(1, await shop.AuditedAsync("onboarding.close"));
        Assert.Equal(0, await shop.AuditedAsync("onboarding.trading"));
    }

    [Fact]
    public async Task A_box_signup_ends_where_the_shop_is_made()
    {
        await using var shop = await IdentityShop.OpenAsync();
        var id = await shop.SignUpAsync("1 hour", offer: "box");
        await shop.Database.RunAsync($"UPDATE registration_request SET completed_at = now() WHERE id = '{id}'");
        await shop.StartAsync<SignupFlow>(id, new CommandContext(id, "test"));

        await shop.RunEndsAsync($"onboarding-{id}", "registration_workflow_run");
        await Until.TrueAsync(async () =>
            await shop.AuditedAsync("onboarding.registration.provisioned", "registration_audit_log") == 1
        );
        await Task.Delay(1_000);
        Assert.Equal(0, await shop.AuditedAsync("onboarding.start"));
    }

    [Fact]
    public async Task The_first_accepted_sale_wakes_the_waiting_shop()
    {
        await using var shop = await IdentityShop.OpenAsync();
        await shop.SignUpAsync("1 hour", shop.Org);
        await shop.Database.RunAsync(
            $"UPDATE registration_request SET completed_at=now(); INSERT INTO onboarding (org_id) VALUES ('{shop.Org}') ON CONFLICT DO NOTHING"
        );
        await shop.StartAsync<SignupFlow>(shop.Org);
        await shop.WaitsAsync(Instance(shop));

        var sales = new Shopper.Application.Sales.SaleAcceptance(shop.Worker.Commands);
        await sales.AcceptAsync(Accounts.Register, Accounts.Sales.First(), Accounts.Proof, default);
        await shop.RunEndsAsync(Instance(shop));
        Assert.Equal("trading", await shop.Database.OneAsync("SELECT status FROM onboarding"));
        Assert.Equal(1, await shop.AuditedAsync("onboarding.trading"));
    }

    private static string Instance(IdentityShop shop) => $"onboarding-{shop.Org}";
}
