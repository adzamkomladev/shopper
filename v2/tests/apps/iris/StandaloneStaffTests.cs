using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class StandaloneStaffTests
{
    private const string Password = "staff-test-password-2026";
    private const string Pin = "6285";

    [Fact]
    public async Task Owner_creates_local_staff_with_password_and_pin_once_without_exposing_credentials_in_audit()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var staff = await client.DeskAsync("staff", "", "", 0, owner.Token);
        var create = Assert.Single(staff.Actions, action => action.Key == "create");
        var roleField = Assert.Single(create.Fields, field => field.Key == "role");
        Assert.Equal("", roleField.Value);
        var role = Assert.Single(roleField.Options!, option =>
            option.Label.Equals("cashier", StringComparison.OrdinalIgnoreCase)
        );
        Assert.DoesNotContain(Assert.Single(create.Fields, field => field.Key == "role").Options!, option =>
            option.Label.Equals("superadmin", StringComparison.OrdinalIgnoreCase)
        );
        var fields = new Dictionary<string, string>
        {
            ["name"] = "Kofi Mensah",
            ["email"] = "kofi@example.test",
            ["role"] = role.Value,
            ["password"] = Password,
            ["pin"] = Pin,
        };
        var edit = new DeskEdit("staff", "create", Guid.CreateVersion7(), "", "", fields);
        var noRole = edit with
        {
            RequestId = Guid.CreateVersion7(),
            Values = new(fields) { ["role"] = "" },
        };
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(noRole, owner.Token));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM \"user\" WHERE email='kofi@example.test'"));
        await client.SubmitAsync(edit, owner.Token);
        await client.SubmitAsync(edit, owner.Token);
        var id = await database.OneAsync("SELECT id FROM \"user\" WHERE email='kofi@example.test'");
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM \"user\" WHERE email='kofi@example.test'"));
        Assert.Equal(role.Value, await database.OneAsync($"SELECT role_id FROM member WHERE user_id='{id}'"));
        Assert.NotEmpty((await client.ManageAsync("kofi@example.test", Password, "")).Token);
        Assert.Equal(id, (await register.SignInAsync(shop, database, "Kofi Mensah", Pin)).UserId.ToString());
        var passwordHash = await database.OneAsync($"SELECT password FROM account WHERE user_id='{id}'");
        var pinHash = await database.OneAsync($"SELECT pin_hash FROM cashier_pin WHERE user_id='{id}'");
        var audit = await database.OneAsync("SELECT coalesce(string_agg(payload::text, ''),'') FROM audit_log");
        foreach (var secret in new[] { Password, Pin, passwordHash, pinHash })
            Assert.DoesNotContain(secret, audit);
        var duplicate = edit with { RequestId = Guid.CreateVersion7() };
        Assert.Equal(
            "CONFLICT",
            (await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(duplicate, owner.Token))).Code
        );
        var protectedRole = await database.OneAsync("SELECT id FROM role WHERE protected_owner");
        var elevated = edit with
        {
            RequestId = Guid.CreateVersion7(),
            Values = new(fields) { ["email"] = "other@example.test", ["role"] = protectedRole },
        };
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(elevated, owner.Token));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM \"user\" WHERE email='other@example.test'"));
    }

    [Theory]
    [InlineData("user.write")]
    [InlineData("role.write")]
    [InlineData("cashier.pin.assign")]
    public async Task All_staff_and_pin_grants_are_required_to_create_local_staff(string revoked)
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await database.RevokeAsync(revoked);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        Assert.DoesNotContain((await client.DeskAsync("staff", "", "", 0, owner.Token)).Actions, action =>
            action.Key == "create"
        );
        var role = await database.OneAsync("SELECT id FROM role WHERE name='cashier'");
        var edit = new DeskEdit(
            "staff",
            "create",
            Guid.CreateVersion7(),
            "",
            "",
            new()
            {
                ["name"] = "Kofi Mensah",
                ["email"] = "kofi@example.test",
                ["role"] = role,
                ["password"] = Password,
                ["pin"] = Pin,
            }
        );
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(edit, owner.Token));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM \"user\" WHERE email='kofi@example.test'"));
    }

    [Fact]
    public async Task Hosted_shop_cannot_create_a_local_password_and_pin_colleague()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await box.KillAsync();
        box.Settings["SHOPPER_PUBLIC_ORIGIN"] = "https://example.test";
        await box.StartAsync();
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        Assert.DoesNotContain((await client.DeskAsync("staff", "", "", 0, owner.Token)).Actions, action =>
            action.Key == "create"
        );
        var role = await database.OneAsync("SELECT id FROM role WHERE name='cashier'");
        var edit = new DeskEdit(
            "staff",
            "create",
            Guid.CreateVersion7(),
            "",
            "",
            new()
            {
                ["name"] = "Kofi Mensah",
                ["email"] = "kofi@example.test",
                ["role"] = role,
                ["password"] = Password,
                ["pin"] = Pin,
            }
        );
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(edit, owner.Token));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM \"user\" WHERE email='kofi@example.test'"));
    }
}
