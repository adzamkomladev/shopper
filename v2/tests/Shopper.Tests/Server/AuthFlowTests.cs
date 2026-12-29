using Shopper.Application.Verification;
using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>Invitations and signup links lapse on time through the real worker, once, and only in their own shop.</summary>
public sealed class AuthFlowTests
{
    [Fact]
    public async Task An_invitation_lapses_once_although_it_was_started_twice()
    {
        await using var shop = await IdentityShop.OpenAsync();
        var id = await shop.InviteAsync("2 seconds");
        await shop.StartAsync<InvitationFlow>(id);
        await shop.StartAsync<InvitationFlow>(id);
        Assert.Equal("pending", await StatusAsync(shop, id));

        await shop.RunEndsAsync(id.ToString());

        Assert.Equal("expired", await StatusAsync(shop, id));
        Assert.Equal(1, await shop.AuditedAsync("auth.invitation.start"));
        Assert.Equal(1, await shop.AuditedAsync("auth.invitation.expire"));
        Assert.Equal(1, await shop.AuditedAsync("auth.invitation.end"));
        Assert.Equal("1", await shop.Database.OneAsync("SELECT count(*) FROM runwick.wf_runs"));
        Assert.Equal("0", await shop.Database.OneAsync("SELECT count(*) FROM audit_log WHERE payload::text LIKE '%ama@shop%'"));
    }

    [Fact]
    public async Task An_invitation_that_ran_out_while_the_box_was_off_lapses_when_it_returns()
    {
        await using var shop = await IdentityShop.OpenAsync();
        var id = await shop.InviteAsync("1 hour");
        await shop.StartAsync<InvitationFlow>(id);
        await shop.WaitsAsync(id.ToString());
        await shop.RestartAsync(() =>
            shop.Database.RunAsync($"UPDATE invitation SET expires_at = now() - interval '1 minute' WHERE id = '{id}'")
        );
        Assert.True(await shop.WakeAsync<InvitationFlow>(id));

        await shop.RunEndsAsync(id.ToString());
        Assert.Equal("expired", await StatusAsync(shop, id));
        Assert.Equal(1, await shop.AuditedAsync("auth.invitation.expire"));
    }

    [Fact]
    public async Task An_accepted_invitation_ends_its_wait_and_is_left_alone()
    {
        await using var shop = await IdentityShop.OpenAsync();
        var id = await shop.InviteAsync("1 hour");
        await shop.StartAsync<InvitationFlow>(id);
        await shop.Database.RunAsync($"UPDATE invitation SET status = 'accepted' WHERE id = '{id}'");
        await shop.WakeAsync<InvitationFlow>(id);

        await shop.RunEndsAsync(id.ToString());
        Assert.Equal("accepted", await StatusAsync(shop, id));
        Assert.Equal(0, await shop.AuditedAsync("auth.invitation.expire"));
        // A wake that arrives after the end changes nothing.
        await shop.WakeAsync<InvitationFlow>(id);
        await Task.Delay(1_000);
        Assert.Equal(1, await shop.AuditedAsync("auth.invitation.end"));
    }

    [Fact]
    public async Task Another_shop_cannot_start_or_wake_an_invitation()
    {
        await using var shop = await IdentityShop.OpenAsync();
        var id = await shop.InviteAsync("1 hour");
        var other = Guid.CreateVersion7();
        await shop.Database.RunAsync($"INSERT INTO org (id, name, slug) VALUES ('{other}', 'Other shop', 'other-shop')");
        var stranger = new CommandContext(other, "test");
        var refused = await Assert.ThrowsAsync<RuleException>(() => shop.StartAsync<InvitationFlow>(id, stranger));
        Assert.Equal("not_found", refused.Code);
        await shop.StartAsync<InvitationFlow>(id);
        Assert.False(await shop.WakeAsync<InvitationFlow>(id, stranger));
    }

    [Fact]
    public async Task A_run_v1_already_drives_is_not_taken_over()
    {
        await using var shop = await IdentityShop.OpenAsync();
        var id = await shop.InviteAsync("1 hour");
        await shop.Database.RunAsync(
            $"""
            INSERT INTO workflow_run (org_id, instance_id, business_key, type, current_step, status)
            VALUES ('{shop.Org}', '{id}', '{id}', 'invitation', 'delivery-0', 'waiting')
            """
        );
        var refused = await Assert.ThrowsAsync<RuleException>(() => shop.StartAsync<InvitationFlow>(id));
        Assert.Equal("workflow_exists", refused.Code);
        Assert.False(await shop.WakeAsync<InvitationFlow>(id));
        Assert.Equal(
            "delivery-0",
            await shop.Database.OneAsync($"SELECT current_step FROM workflow_run WHERE instance_id = '{id}'")
        );
        Assert.Equal("0", await shop.Database.OneAsync("SELECT count(*) FROM runwick.wf_runs"));
    }

    [Fact]
    public async Task A_signup_link_lapses_in_the_signup_s_own_records()
    {
        await using var shop = await IdentityShop.OpenAsync();
        var id = await shop.SignUpAsync("2 seconds");
        await shop.StartAsync<RegistrationLinkFlow>(id, new CommandContext(id, "test"));

        await shop.RunEndsAsync(id.ToString(), "registration_workflow_run");

        Assert.Equal(
            "expired",
            await shop.Database.OneAsync(
                "SELECT payload->>'status' FROM registration_audit_log WHERE command = 'auth.registration.end'"
            )
        );
        // The signup's chain starts at one and links each row to the last.
        Assert.Equal(
            "0",
            await shop.Database.OneAsync(
                """
                SELECT count(*) FROM registration_audit_log a LEFT JOIN registration_audit_log b
                  ON b.org_id = a.org_id AND b.chain_seq = a.chain_seq - 1
                WHERE a.prev_hash <> coalesce(b.hash, repeat('0', 64))
                """
            )
        );
        Assert.Equal(0, await shop.AuditedAsync("auth.registration.end"));
    }

    private static Task<string> StatusAsync(IdentityShop shop, Guid id) =>
        shop.Database.OneAsync($"SELECT status FROM invitation WHERE id = '{id}'");
}
