using System.Text.RegularExpressions;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed partial class ManagementIdentityCaptureTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Id_can_be_skipped_only_when_the_shop_allows_it(bool required)
    {
        await _db.RunAsync($"UPDATE org SET kyc_id_required={required.ToString().ToLowerInvariant()} WHERE id='{_org}'");
        await SubmitAsync("customers", "verify-credit", await RowAsync("customers", _customer), new() { ["limit"] = "42.00" });
        var id = await _db.OneAsync($"SELECT id FROM kyc_case WHERE org_id='{_org}' AND customer_id='{_customer}'");
        await SubmitAsync("kyc", "verify", await RowAsync("kyc", id), new() { ["code"] = await CodeAsync() });
        var row = await RowAsync("kyc", id);
        if (required)
        {
            Assert.DoesNotContain(row.Actions, a => a.Key == "skip");
            await Assert.ThrowsAsync<ServerRefused>(() => SubmitAsync("kyc", "skip", row, new()));
            Assert.Equal("id_needed", await _db.OneAsync($"SELECT status FROM kyc_case WHERE id='{id}'"));
            return;
        }
        Assert.Contains(row.Actions, a => a.Key == "skip");
        await SubmitAsync("kyc", "skip", row, new());
        Assert.Equal("review|true", await _db.OneAsync($"SELECT status||'|'||(id_type IS NULL) FROM kyc_case WHERE id='{id}'"));
    }

    [Fact]
    public async Task Failed_text_can_be_resent_and_the_previous_code_no_longer_works()
    {
        var first = true;
        _sms.Answers[ShopAccountTests.Send] = () =>
        {
            if (!first)
                return (200, """{"status":"success"}""");
            first = false;
            return (503, """{"status":"error"}""");
        };
        await SubmitAsync("customers", "verify-credit", await RowAsync("customers", _customer), new() { ["limit"] = "42.00" });
        var id = await _db.OneAsync($"SELECT id FROM kyc_case WHERE org_id='{_org}' AND customer_id='{_customer}'");
        var old = await CodeAsync();
        await SubmitAsync("kyc", "resend", await RowAsync("kyc", id), new());
        await Until.TrueAsync(
            async () => await _db.OneAsync($"SELECT otp_sends FROM kyc_case WHERE id='{id}'") == "2",
            () => _box.Log,
            30
        );
        await Until.TrueAsync(
            () => Task.FromResult(_sms.Asked.Count(a => a.Path == ShopAccountTests.Send) >= 2),
            () => _box.Log,
            30
        );
        var current = Regex
            .Match((string)_sms.Asked.Last(a => a.Path == ShopAccountTests.Send).Body!["message"]!, @"\b\d{6}\b")
            .Value;
        Assert.Equal(6, current.Length);
        Assert.NotEqual(old, current);
        var row = await RowAsync("kyc", id);
        await Assert.ThrowsAsync<ServerRefused>(() => SubmitAsync("kyc", "verify", row, new() { ["code"] = old }));
        await SubmitAsync("kyc", "verify", await RowAsync("kyc", id), new() { ["code"] = current });
        Assert.Equal("id_needed", await _db.OneAsync($"SELECT status FROM kyc_case WHERE id='{id}'"));
    }

    [Fact]
    public async Task A_cashier_without_identity_permissions_cannot_read_the_checks()
    {
        var cashier = await _client.ManageAsync("efua@makola.test", "makola-cashier", "makola");
        await Assert.ThrowsAsync<ServerRefused>(() => _client.DeskAsync("kyc", "", "", 0, cashier.Token));
    }
}
