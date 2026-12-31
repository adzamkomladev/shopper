using Shopper.Sync;

namespace Shopper.Tests.BoxProcess;

public sealed partial class ManagementIdentityCaptureTests
{
    [Fact]
    public async Task Changing_accepted_ids_updates_pending_capture_and_refuses_an_old_choice()
    {
        var cashier = await _client.ManageAsync("efua@makola.test", "makola-cashier", "makola");
        await Assert.ThrowsAsync<ServerRefused>(() => _client.DeskAsync("policies", "", "", 0, cashier.Token));
        var policy = await RowAsync("policies", _org);
        var action = Assert.Single(policy.Actions, a => a.Key == "kyc");
        string[] fields = ["proof", "ghana_card", "passport", "voter_id", "drivers_licence"];
        Assert.All(fields, key => Assert.Contains(action.Fields, field => field.Key == key));
        var none = fields.ToDictionary(key => key, _ => "no");
        none["proof"] = "yes";
        await Assert.ThrowsAsync<ServerRefused>(() => SubmitAsync("policies", "kyc", policy, none));
        await SubmitAsync("customers", "verify-credit", await RowAsync("customers", _customer), new() { ["limit"] = "42.00" });
        var id = await _db.OneAsync($"SELECT id FROM kyc_case WHERE org_id='{_org}' AND customer_id='{_customer}'");
        await SubmitAsync("kyc", "verify", await RowAsync("kyc", id), new() { ["code"] = await CodeAsync() });
        var old = await RowAsync("kyc", id);
        var before = Assert.Single(Assert.Single(old.Actions, a => a.Key == "identify").Fields, f => f.Key == "type");
        Assert.Contains(before.Options!, option => option.Value == "passport");
        var narrowed = new Dictionary<string, string>(none) { ["ghana_card"] = "yes" };
        await SubmitAsync("policies", "kyc", await RowAsync("policies", _org), narrowed);
        await Assert.ThrowsAsync<ServerRefused>(() =>
            SubmitAsync(
                "kyc",
                "identify",
                old,
                new()
                {
                    ["type"] = "passport",
                    ["number"] = "AB123456",
                    ["name"] = "Kofi Asare",
                }
            )
        );
        var fresh = await RowAsync("kyc", id);
        var types = Assert.Single(Assert.Single(fresh.Actions, a => a.Key == "identify").Fields, f => f.Key == "type");
        Assert.Equal(["ghana_card"], types.Options!.Select(option => option.Value));
        await Assert.ThrowsAsync<ServerRefused>(() =>
            SubmitAsync(
                "kyc",
                "identify",
                fresh,
                new()
                {
                    ["type"] = "passport",
                    ["number"] = "AB123456",
                    ["name"] = "Kofi Asare",
                }
            )
        );
        Assert.Equal("id_needed", await _db.OneAsync($"SELECT status FROM kyc_case WHERE id='{id}'"));
        Assert.Equal(
            "1",
            await _db.OneAsync(
                $"SELECT count(*) FROM audit_log WHERE org_id='{_org}' AND command='management.change' AND payload->>'section'='policies' AND payload->>'action'='kyc'"
            )
        );
    }
}
