using Shopper.Application.Verification;
using Shopper.Domain;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>Business and customer checks through the real worker: each case moves only when its own row says so.</summary>
public sealed class VerificationFlowTests
{
    [Fact]
    public async Task A_failed_business_check_goes_back_to_the_owner_and_a_resubmission_is_checked_afresh()
    {
        await using var shop = await IdentityShop.OpenAsync();
        await shop.SubmitBusinessAsync(tin: "12345");
        await shop.StartAsync<KybFlow>(shop.Org);
        await shop.StartAsync<KybFlow>(shop.Org);
        await shop.RunEndsAsync(Business(shop, 1));

        Assert.Equal("checks_failed", await StatusAsync(shop));
        Assert.Equal(
            ["tin"],
            await shop.Database.RowsAsync(
                "SELECT c->>'check' FROM kyb_case, jsonb_array_elements(checks) c WHERE NOT (c->>'ok')::boolean"
            )
        );
        Assert.Equal(1, await shop.AuditedAsync("kyb.checks"));
        Assert.Equal("0", await shop.Database.OneAsync("SELECT count(*) FROM audit_log WHERE payload::text LIKE '%GHA-%'"));

        await shop.SubmitBusinessAsync();
        await shop.StartAsync<KybFlow>(shop.Org);
        await Until.TrueAsync(async () => await shop.AuditedAsync("kyb.checks") == 2);
        await shop.WaitsAsync(Business(shop, 2));
        // The bank and the scans' bytes are still unchecked, so no reviewer sees it yet and the audit says why.
        Assert.Equal("submitted", await StatusAsync(shop));
        Assert.Equal(
            """["documents", "settlement_bank"]""",
            await shop.Database.OneAsync(
                "SELECT payload->>'pending' FROM audit_log WHERE command = 'kyb.checks' ORDER BY chain_seq DESC LIMIT 1"
            )
        );
    }

    [Fact]
    public async Task A_document_that_belongs_to_no_upload_of_the_shop_fails_the_check()
    {
        await using var shop = await IdentityShop.OpenAsync();
        await shop.SubmitBusinessAsync();
        await shop.Database.RunAsync(
            $"UPDATE kyb_case SET directors = jsonb_set(directors, '{{0,cardAssetId}}', '\"{Guid.CreateVersion7()}\"')"
        );
        await shop.StartAsync<KybFlow>(shop.Org);
        await shop.RunEndsAsync(Business(shop, 1));
        Assert.Equal("checks_failed", await StatusAsync(shop));
    }

    [Fact]
    public async Task An_approval_lapses_on_its_day_and_keeps_its_payout_account()
    {
        await using var shop = await IdentityShop.OpenAsync();
        await shop.SubmitBusinessAsync();
        await shop.Database.RunAsync("UPDATE kyb_case SET status = 'approved', decided_at = now(), subaccount_code = 'ACCT_1'");
        await shop.StartAsync<KybFlow>(shop.Org);
        await shop.WaitsAsync(Business(shop, 1));
        await shop.RestartAsync(() => shop.Database.RunAsync("UPDATE kyb_case SET expires_on = current_date - 1"));
        await shop.WakeAsync<KybFlow>(shop.Org);

        await shop.RunEndsAsync(Business(shop, 1));
        Assert.Equal("expired", await StatusAsync(shop));
        Assert.Equal("ACCT_1", await shop.Database.OneAsync("SELECT subaccount_code FROM kyb_case"));
        Assert.Equal(1, await shop.AuditedAsync("kyb.expire"));
        Assert.Equal(1, await shop.AuditedAsync("kyb.close"));
    }

    [Fact]
    public async Task A_business_run_v1_still_drives_is_not_taken_over()
    {
        await using var shop = await IdentityShop.OpenAsync();
        await shop.SubmitBusinessAsync();
        await shop.Database.RunAsync(
            $"""
            INSERT INTO workflow_run (org_id, instance_id, business_key, type, current_step, status)
            VALUES ('{shop.Org}', 'kyb-{shop.Org}', 'kyb-{shop.Org}', 'kyb', 'checks-1', 'waiting')
            """
        );
        var refused = await Assert.ThrowsAsync<RuleException>(() => shop.StartAsync<KybFlow>(shop.Org));
        Assert.Equal("workflow_exists", refused.Code);
    }

    [Theory]
    [InlineData("otp_sent")]
    [InlineData("review")]
    public async Task A_customer_case_expires_at_the_deadline_of_the_stage_it_is_in(string stage)
    {
        await using var shop = await IdentityShop.OpenAsync();
        var id = await shop.CreditCaseAsync(stage, "2 seconds");
        await shop.StartAsync<KycFlow>(id);
        await shop.StartAsync<KycFlow>(id);

        await shop.RunEndsAsync(id.ToString());

        Assert.Equal(
            "expired",
            await shop.Database.OneAsync($"SELECT status FROM kyc_case WHERE id = '{id}' AND otp_digest IS NULL")
        );
        Assert.Equal(1, await shop.AuditedAsync("kyc.expire"));
        Assert.Equal("0", await shop.Database.OneAsync("SELECT count(*) FROM audit_log WHERE payload::text LIKE '%241234567%'"));
    }

    [Fact]
    public async Task A_verified_code_moves_the_wait_to_the_decision_window_across_a_restart()
    {
        await using var shop = await IdentityShop.OpenAsync();
        var id = await shop.CreditCaseAsync("otp_sent", "3 seconds");
        await shop.StartAsync<KycFlow>(id);
        await shop.WaitsAsync(id.ToString());
        await shop.RestartAsync(() =>
            shop.Database.RunAsync(
                $"UPDATE kyc_case SET status = 'id_needed', decision_due_at = now() + interval '7 days' WHERE id = '{id}'"
            )
        );
        await Task.Delay(4_000);

        Assert.Equal("id_needed", await shop.Database.OneAsync($"SELECT status FROM kyc_case WHERE id = '{id}'"));
        Assert.Equal(0, await shop.AuditedAsync("kyc.expire"));
        await shop.WaitsAsync(id.ToString());
    }

    private static string Business(IdentityShop shop, int version) => $"kyb-{shop.Org}-{version}";

    private static Task<string> StatusAsync(IdentityShop shop) => shop.Database.OneAsync("SELECT status FROM kyb_case");
}
