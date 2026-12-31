using System.Security.Cryptography;
using System.Text;
using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed partial class ManagementIdentityCaptureTests
{
    [Fact]
    public async Task Starting_a_check_requires_unscoped_authority_and_only_one_open_case()
    {
        var customer = await RowAsync("customers", _customer);
        var staff = await RowAsync("staff", _staff);
        var cashier = await _client.ManageAsync("efua@makola.test", "makola-cashier", "makola");
        var role = await _db.OneAsync("SELECT id FROM role WHERE name='admin'");
        var credit = new DeskEdit(
            "customers",
            "verify-credit",
            Guid.CreateVersion7(),
            customer.Id,
            customer.Version,
            new() { ["limit"] = "42.00" }
        );
        var staffCheck = new DeskEdit(
            "staff",
            "verify-role",
            Guid.CreateVersion7(),
            staff.Id,
            staff.Version,
            new() { ["phone"] = "0205556677", ["role"] = role }
        );
        await Assert.ThrowsAsync<ServerRefused>(() => _client.SubmitAsync(credit, cashier.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => _client.SubmitAsync(staffCheck, cashier.Token));
        await _db.RunAsync(
            $"INSERT INTO member_branch(org_id,member_id,branch_id) SELECT m.org_id,m.id,b.id FROM member m JOIN \"user\" u ON u.id=m.user_id JOIN branch b ON b.org_id=m.org_id WHERE u.email='yaw@makola.test' LIMIT 1"
        );
        var limited = await _client.ManageAsync("yaw@makola.test", "makola-manager", "makola");
        await Assert.ThrowsAsync<ServerRefused>(() => _client.SubmitAsync(credit, limited.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => _client.SubmitAsync(staffCheck, limited.Token));
        await _client.SubmitAsync(credit, _token);
        await Assert.ThrowsAsync<ServerRefused>(() =>
            SubmitAsync("customers", "verify-credit", customer, new() { ["limit"] = "42.00" })
        );
        Assert.Equal(
            "1",
            await _db.OneAsync(
                $"SELECT count(*) FROM kyc_case WHERE org_id='{_org}' AND customer_id='{_customer}' AND status IN ('otp_sent','id_needed','review')"
            )
        );
    }

    [Fact]
    public async Task A_previously_used_id_is_flagged_for_review()
    {
        const string number = "GHA-123456789-0";
        var fingerprint = Convert.ToHexStringLower(
            HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(SignupTests.Secret),
                Encoding.UTF8.GetBytes($"shopper:kyc-id:ghana_card:{number}")
            )
        );
        var other = Guid.CreateVersion7();
        var owner = await _db.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'");
        await _db.RunAsync(
            $"""
            INSERT INTO customer(id,org_id,name,phone) VALUES ('{other}','{_org}','Other Person','0201112233');
            INSERT INTO kyc_case(org_id,customer_id,purpose,requested_limit,phone,status,opened_by,id_type,id_fingerprint,id_masked,full_name)
            VALUES ('{_org}','{other}','credit',10000,'0201112233','review','{owner}','ghana_card','{fingerprint}','GHA-•••••••89-0','Other Person');
            """
        );
        await SubmitAsync("customers", "verify-credit", await RowAsync("customers", _customer), new() { ["limit"] = "42.00" });
        var id = await _db.OneAsync($"SELECT id FROM kyc_case WHERE org_id='{_org}' AND customer_id='{_customer}'");
        var code = await CodeAsync();
        await SubmitAsync("kyc", "verify", await RowAsync("kyc", id), new() { ["code"] = code });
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
        Assert.Contains("another person", (await RowAsync("kyc", id)).Detail);
    }

    [Fact]
    public async Task Wrong_codes_lock_after_five_and_an_expired_code_cannot_verify()
    {
        await SubmitAsync("customers", "verify-credit", await RowAsync("customers", _customer), new() { ["limit"] = "42.00" });
        var id = await _db.OneAsync($"SELECT id FROM kyc_case WHERE org_id='{_org}' AND customer_id='{_customer}'");
        var code = await CodeAsync();
        var wrong = code == "000000" ? "000001" : "000000";
        foreach (var _ in Enumerable.Range(0, 5))
        {
            var row = await RowAsync("kyc", id);
            await Assert.ThrowsAsync<ServerRefused>(() => SubmitAsync("kyc", "verify", row, new() { ["code"] = wrong }));
        }
        Assert.Equal("5", await _db.OneAsync($"SELECT otp_attempts FROM kyc_case WHERE id='{id}'"));
        var locked = await RowAsync("kyc", id);
        await Assert.ThrowsAsync<ServerRefused>(() => SubmitAsync("kyc", "verify", locked, new() { ["code"] = code }));
        await SubmitAsync("kyc", "resend", await RowAsync("kyc", id), new());
        await Until.TrueAsync(async () => await _db.OneAsync($"SELECT otp_sends FROM kyc_case WHERE id='{id}'") == "2");
        await SubmitAsync("kyc", "resend", await RowAsync("kyc", id), new());
        await Until.TrueAsync(async () => await _db.OneAsync($"SELECT otp_sends FROM kyc_case WHERE id='{id}'") == "3");
        var maximum = await RowAsync("kyc", id);
        await Assert.ThrowsAsync<ServerRefused>(() => SubmitAsync("kyc", "resend", maximum, new()));
        await _db.RunAsync($"UPDATE kyc_case SET otp_expires_at=now()-interval '1 second' WHERE id='{id}'");
        var expired = await RowAsync("kyc", id);
        await Assert.ThrowsAsync<ServerRefused>(() => SubmitAsync("kyc", "verify", expired, new() { ["code"] = code }));
        Assert.NotEqual("id_needed", await _db.OneAsync($"SELECT status FROM kyc_case WHERE id='{id}'"));
    }
}
