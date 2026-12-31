using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed partial class ManagementIdentityCaptureTests : IAsyncLifetime
{
    private Database _db = null!;
    private Box _box = null!;
    private FakePaystack _sms = null!;
    private ShopClient _client = null!;
    private string _token = "";
    private string _org = "";
    private string _customer = "";
    private string _staff = "";

    public async ValueTask InitializeAsync()
    {
        _db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(_db);
        _org = register.Scope.OrgId.ToString();
        _customer = await _db.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'");
        _staff = await _db.OneAsync("SELECT id FROM \"user\" WHERE email='efua@makola.test'");
        _sms = new FakePaystack();
        _box = await Box.StartAsync(_db);
        ShopAccountTests.Texts(_box, _sms);
        await SignupTests.EnableAsync(_box, _sms);
        _client = new ShopClient(_box.Address, new ServerTrust(null));
        _token = (await _client.ManageAsync("ama@makola.test", "makola-owner", "makola")).Token;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _box.DisposeAsync();
        _sms.Dispose();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Credit_check_verifies_a_text_and_sighted_id_before_approval()
    {
        var customer = await RowAsync("customers", _customer);
        Assert.Contains(customer.Actions, action => action.Key == "verify-credit");
        await SubmitAsync("customers", "verify-credit", customer, new() { ["limit"] = "42.00" });
        var id = await _db.OneAsync($"SELECT id FROM kyc_case WHERE org_id='{_org}' AND customer_id='{_customer}'");
        Assert.Equal("otp_sent|420000", await _db.OneAsync($"SELECT status||'|'||requested_limit FROM kyc_case WHERE id='{id}'"));
        var code = await CodeAsync();
        Assert.Equal(
            "1",
            await _db.OneAsync($"SELECT count(*) FROM workflow_run WHERE instance_id='{id}' AND type='kyc' AND engine='runwick'")
        );
        var pending = await RowAsync("kyc", id);
        await Assert.ThrowsAsync<ServerRefused>(() =>
            SubmitAsync("kyc", "verify", pending, new() { ["code"] = code == "000000" ? "000001" : "000000" })
        );
        Assert.Equal("1", await _db.OneAsync($"SELECT otp_attempts FROM kyc_case WHERE id='{id}'"));
        await SubmitAsync("kyc", "verify", await RowAsync("kyc", id), new() { ["code"] = code });
        const string number = "GHA-123456789-0";
        await SubmitAsync(
            "kyc",
            "identify",
            await RowAsync("kyc", id),
            new()
            {
                ["type"] = "ghana_card",
                ["number"] = number,
                ["name"] = "Kofi Asare",
            }
        );
        var fingerprint = Convert.ToHexStringLower(
            HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(SignupTests.Secret),
                Encoding.UTF8.GetBytes($"shopper:kyc-id:ghana_card:{number}")
            )
        );
        Assert.Equal(fingerprint, await _db.OneAsync($"SELECT id_fingerprint FROM kyc_case WHERE id='{id}'"));
        Assert.Equal("GHA-•••••••89-0", await _db.OneAsync($"SELECT id_masked FROM kyc_case WHERE id='{id}'"));
        var row = await RowAsync("kyc", id);
        await Assert.ThrowsAsync<ServerRefused>(() =>
            SubmitAsync(
                "kyc",
                "approve",
                row,
                new()
                {
                    ["limit"] = "42.00",
                    ["sighted"] = "no",
                    ["note"] = "Reviewed",
                }
            )
        );
        await SubmitAsync(
            "kyc",
            "approve",
            await RowAsync("kyc", id),
            new()
            {
                ["limit"] = "42.00",
                ["sighted"] = "yes",
                ["note"] = "Reviewed",
            }
        );
        Assert.Equal("approved|420000", await _db.OneAsync($"SELECT status||'|'||approved_limit FROM kyc_case WHERE id='{id}'"));
        Assert.Equal(
            "420000|true",
            await _db.OneAsync($"SELECT credit_limit||'|'||(kyc_verified_at IS NOT NULL) FROM customer WHERE id='{_customer}'")
        );
        Assert.Equal(
            "0",
            await _db.OneAsync(
                $"SELECT count(*) FROM audit_log WHERE (entity_id='{id}' OR (command='management.change' AND payload->>'record' IN ('{id}','{_customer}'))) AND (payload::text LIKE '%{number}%' OR payload->>'code'='{code}' OR payload::text LIKE '%{fingerprint}%')"
            )
        );
        Assert.Equal(
            "0",
            await _db.OneAsync(
                $"SELECT count(*) FROM kyc_case WHERE id='{id}' AND (to_jsonb(kyc_case)::text LIKE '%{number}%' OR otp_digest='{code}')"
            )
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Staff_role_check_applies_only_an_approved_role(bool approve)
    {
        var role = await _db.OneAsync("SELECT id FROM role WHERE name='admin'");
        var before = await _db.OneAsync($"SELECT role_id FROM member WHERE org_id='{_org}' AND user_id='{_staff}'");
        var staff = await RowAsync("staff", _staff);
        Assert.Contains(staff.Actions, action => action.Key == "verify-role");
        await SubmitAsync("staff", "verify-role", staff, new() { ["phone"] = "0205556677", ["role"] = role });
        var id = await _db.OneAsync($"SELECT id FROM kyc_case WHERE org_id='{_org}' AND member_id='{_staff}'");
        var code = await CodeAsync();
        await SubmitAsync("kyc", "verify", await RowAsync("kyc", id), new() { ["code"] = code });
        await SubmitAsync(
            "kyc",
            "identify",
            await RowAsync("kyc", id),
            new()
            {
                ["type"] = "ghana_card",
                ["number"] = "GHA-123456789-0",
                ["name"] = "Efua Mensah",
            }
        );
        await SubmitAsync(
            "kyc",
            approve ? "approve" : "reject",
            await RowAsync("kyc", id),
            approve
                ? new()
                {
                    ["note"] = "Verified",
                    ["sighted"] = "yes",
                    ["role"] = role,
                }
                : new() { ["note"] = "Not verified" }
        );
        Assert.Equal(approve ? "approved" : "rejected", await _db.OneAsync($"SELECT status FROM kyc_case WHERE id='{id}'"));
        Assert.Equal(
            approve ? role : before,
            await _db.OneAsync($"SELECT role_id FROM member WHERE org_id='{_org}' AND user_id='{_staff}'")
        );
    }

    private async Task<string> CodeAsync()
    {
        await Until.TrueAsync(() => Task.FromResult(_sms.Asked.Any(a => a.Path == ShopAccountTests.Send)), () => _box.Log, 30);
        var code = Regex
            .Match((string)_sms.Asked.Last(a => a.Path == ShopAccountTests.Send).Body!["message"]!, @"\b\d{6}\b")
            .Value;
        Assert.Equal(6, code.Length);
        return code;
    }

    private async Task<DeskRow> RowAsync(string section, string id) =>
        Assert.Single((await _client.DeskAsync(section, "", "", 0, _token)).Rows, r => r.Id == id);

    private Task<DeskResult> SubmitAsync(string section, string action, DeskRow row, Dictionary<string, string> values) =>
        _client.SubmitAsync(new DeskEdit(section, action, Guid.CreateVersion7(), row.Id, row.Version, values), _token);
}
