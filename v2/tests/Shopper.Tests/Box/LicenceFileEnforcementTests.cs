using System.Net;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Persistence.Commands;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class LicenceFileEnforcementTests
{
    [Fact]
    public async Task An_enrolled_till_sells_offline_and_syncs_once_while_back_office_is_locked()
    {
        var root = Environment.GetEnvironmentVariable("SHOPPER_LICENCE_FIXTURES");
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("SHOPPER_LICENCE_TESTS") == "1" && root is not null,
            "Set SHOPPER_LICENCE_TESTS and SHOPPER_LICENCE_FIXTURES for the test issuer."
        );
        var dir = Path.Combine(Path.GetTempPath(), $"shopper-licence-sale-{Guid.CreateVersion7()}");
        Directory.CreateDirectory(dir);
        foreach (var name in new[] { "machine-id", "box.key", "licence.json" })
            File.Copy(Path.Combine(root!, "valid", name), Path.Combine(dir, name));
        try
        {
            await using var database = await Database.EmptyAsync();
            var (shop, register) = await LicenceWorld.CreateAsync(database);
            await database.RunAsync($"UPDATE device_credential SET revoked_at=now() WHERE org_id='{register.Scope.OrgId}'");
            await using var box = await Box.StartAsync(database);
            box.Settings["SHOPPER_LICENCE_DIR"] = dir;
            box.Settings["SHOPPER_MACHINE_ID_FILE"] = Path.Combine(dir, "machine-id");
            await box.KillAsync();
            await box.StartAsync();
            await using var till = await TestTill.EnrolAsync(box, database, shop);
            var cashier = await till.ReadyAsync();
            File.Delete(Path.Combine(dir, "licence.json"));
            await box.KillAsync();
            Assert.NotNull((await till.SellAsync(cashier, "6034000120024", 1_000_000)).Receipt);
            await box.StartAsync();
            await till.Till.SyncOnceAsync();
            await till.Till.SyncOnceAsync();
            Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM sale"));
            Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM journal_entry WHERE source='sale'"));
            Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
            Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM stock_movement WHERE reason='sale'"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Active_seat_limit_blocks_a_new_till_without_revoking_the_existing_one()
    {
        var root = Environment.GetEnvironmentVariable("SHOPPER_LICENCE_FIXTURES");
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("SHOPPER_LICENCE_TESTS") == "1" && root is not null,
            "Set SHOPPER_LICENCE_TESTS and SHOPPER_LICENCE_FIXTURES for the test issuer."
        );
        var dir = Path.Combine(root!, "valid");
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await LicenceWorld.CreateAsync(database);
        var code = await new Enrollment(shop.Commands).IssueAsync(
            new CommandContext(register.Scope.OrgId, "test"),
            register.Scope.BranchId,
            default
        );
        var before = await database.OneAsync(
            $"SELECT count(*) FROM device_credential WHERE org_id='{register.Scope.OrgId}' AND revoked_at IS NULL"
        );
        Assert.Equal("1", before);
        await using var box = await Box.StartAsync(database);
        box.Settings["SHOPPER_LICENCE_DIR"] = dir;
        box.Settings["SHOPPER_MACHINE_ID_FILE"] = Path.Combine(dir, "machine-id");
        await box.KillAsync();
        await box.StartAsync();
        using var response = await box.SendAsync(
            HttpMethod.Post,
            "/api/devices/enroll",
            new EnrollRequest(register.Scope.OrgId, code.Code, "Extra till"),
            null
        );
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(
            before,
            await database.OneAsync(
                $"SELECT count(*) FROM device_credential WHERE org_id='{register.Scope.OrgId}' AND revoked_at IS NULL"
            )
        );
    }

    [Theory]
    [InlineData("valid", false)]
    [InlineData("grace", false)]
    [InlineData("confirmed", false)]
    [InlineData("forged", true)]
    [InlineData("machine", true)]
    [InlineData("key", true)]
    [InlineData("stale", true)]
    [InlineData("malformed", true)]
    [InlineData("bad-confirmation", true)]
    public async Task Existing_v1_licence_files_control_management_writes(string state, bool locked)
    {
        var root = Environment.GetEnvironmentVariable("SHOPPER_LICENCE_FIXTURES");
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("SHOPPER_LICENCE_TESTS") == "1" && root is not null,
            "Set SHOPPER_LICENCE_TESTS and SHOPPER_LICENCE_FIXTURES for the test issuer."
        );
        var dir = Path.Combine(root!, state);
        await using var database = await Database.EmptyAsync();
        await LicenceWorld.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        box.Settings["SHOPPER_LICENCE_DIR"] = dir;
        box.Settings["SHOPPER_MACHINE_ID_FILE"] = Path.Combine(dir, "machine-id");
        await box.KillAsync();
        await box.StartAsync();
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        Assert.NotNull(await client.DeskAsync("customers", "", "", 0, owner.Token));
        if (state == "valid")
        {
            var billing = await client.DeskAsync("billing", "", "", 0, owner.Token);
            Assert.Contains("1 register", billing.Description);
            Assert.DoesNotContain("1 registers", billing.Description);
        }
        var edit = new DeskEdit(
            "customers",
            "add",
            Guid.CreateVersion7(),
            "",
            "",
            new() { ["name"] = "Licence fixture customer", ["phone"] = "0201234567" }
        );
        if (locked)
        {
            var refused = await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(edit, owner.Token));
            Assert.Equal(402, refused.Status);
            Assert.Equal("LICENCE_LOCKED", refused.Code);
        }
        if (!locked)
            await client.SubmitAsync(edit, owner.Token);
        Assert.Equal(
            locked ? "0" : "1",
            await database.OneAsync("SELECT count(*) FROM customer WHERE name='Licence fixture customer'")
        );
    }
}
