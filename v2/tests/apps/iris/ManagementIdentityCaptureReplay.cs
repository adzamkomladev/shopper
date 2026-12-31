using Shopper.Contracts;
using Shopper.Sync;

namespace Shopper.Tests.BoxProcess;

public sealed partial class ManagementIdentityCaptureTests
{
    [Fact]
    public async Task Replaying_a_wrong_code_request_does_not_consume_a_second_attempt()
    {
        await SubmitAsync("customers", "verify-credit", await RowAsync("customers", _customer), new() { ["limit"] = "42.00" });
        var id = await _db.OneAsync($"SELECT id FROM kyc_case WHERE org_id='{_org}' AND customer_id='{_customer}'");
        var code = await CodeAsync();
        var wrong = code == "000000" ? "000001" : "000000";
        var row = await RowAsync("kyc", id);
        var attempt = new DeskEdit("kyc", "verify", Guid.CreateVersion7(), row.Id, row.Version, new() { ["code"] = wrong });
        var first = await Assert.ThrowsAsync<ServerRefused>(() => _client.SubmitAsync(attempt, _token));
        var replay = await Assert.ThrowsAsync<ServerRefused>(() => _client.SubmitAsync(attempt, _token));
        Assert.Equal("OTP_INVALID", first.Code);
        Assert.Equal("OTP_INVALID", replay.Code);
        Assert.Equal("1", await _db.OneAsync($"SELECT otp_attempts FROM kyc_case WHERE id='{id}'"));
        Assert.Equal(
            "1",
            await _db.OneAsync($"SELECT count(*) FROM audit_log WHERE entity_id='{id}' AND command='kyc.otp.check'")
        );
        var changed = attempt with { Values = new() { ["code"] = code } };
        Assert.Equal("CONFLICT", (await Assert.ThrowsAsync<ServerRefused>(() => _client.SubmitAsync(changed, _token))).Code);
        Assert.Equal("otp_sent", await _db.OneAsync($"SELECT status FROM kyc_case WHERE id='{id}'"));
        await SubmitAsync("kyc", "verify", await RowAsync("kyc", id), new() { ["code"] = code });
        Assert.Equal("id_needed", await _db.OneAsync($"SELECT status FROM kyc_case WHERE id='{id}'"));
    }
}
