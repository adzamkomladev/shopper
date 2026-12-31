using System.Net;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Persistence.Commands;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class LicenceEnforcementTests
{
    [Fact]
    public async Task Missing_licence_keeps_owner_reads_but_refuses_audited_management_writes()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("SHOPPER_LICENCE_TESTS") == "1",
            "Set SHOPPER_LICENCE_TESTS=1 and use a box built with the test issuer."
        );
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        var dir = Path.Combine(Path.GetTempPath(), $"shopper-licence-{Guid.CreateVersion7()}");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "machine-id"), "test-machine");
        try
        {
            await using var box = await Box.StartAsync(database);
            box.Settings["SHOPPER_LICENCE_DIR"] = dir;
            box.Settings["SHOPPER_MACHINE_ID_FILE"] = Path.Combine(dir, "machine-id");
            await box.KillAsync();
            await box.StartAsync();
            using var client = new ShopClient(box.Address, new ServerTrust(null));
            var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
            Assert.NotNull(await client.DeskAsync("customers", "", "", 0, owner.Token));
            var edit = new DeskEdit(
                "customers",
                "add",
                Guid.CreateVersion7(),
                "",
                "",
                new() { ["name"] = "Locked customer", ["phone"] = "0201234567" }
            );
            var refused = await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(edit, owner.Token));
            Assert.Equal(402, refused.Status);
            Assert.Equal("LICENCE_LOCKED", refused.Code);
            Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM customer WHERE name='Locked customer'"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Missing_licence_refuses_new_till_enrolment_before_checking_the_code()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("SHOPPER_LICENCE_TESTS") == "1",
            "Set SHOPPER_LICENCE_TESTS=1 and use a box built with the test issuer."
        );
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var dir = Path.Combine(Path.GetTempPath(), $"shopper-licence-{Guid.CreateVersion7()}");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "machine-id"), "test-machine");
        try
        {
            await using var box = await Box.StartAsync(database);
            box.Settings["SHOPPER_LICENCE_DIR"] = dir;
            box.Settings["SHOPPER_MACHINE_ID_FILE"] = Path.Combine(dir, "machine-id");
            await box.KillAsync();
            await box.StartAsync();
            using var response = await box.SendAsync(
                HttpMethod.Post,
                "/api/devices/enroll",
                new EnrollRequest(register.Scope.OrgId, "999999", "Till"),
                null
            );
            Assert.Equal((HttpStatusCode)402, response.StatusCode);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Licence_for_another_shop_refuses_management_and_new_tills()
    {
        var root = Environment.GetEnvironmentVariable("SHOPPER_LICENCE_FIXTURES");
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("SHOPPER_LICENCE_TESTS") == "1" && root is not null,
            "Set SHOPPER_LICENCE_TESTS and SHOPPER_LICENCE_FIXTURES for the test issuer."
        );
        var dir = Path.Combine(root!, "valid");
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        Assert.NotEqual(Guid.Parse("0197a000-0000-7000-8000-0000000000c2"), register.Scope.OrgId);
        await using var box = await Box.StartAsync(database);
        box.Settings["SHOPPER_LICENCE_DIR"] = dir;
        box.Settings["SHOPPER_MACHINE_ID_FILE"] = Path.Combine(dir, "machine-id");
        await box.KillAsync();
        await box.StartAsync();
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        Assert.NotNull(await client.DeskAsync("customers", "", "", 0, owner.Token));
        var edit = new DeskEdit(
            "customers",
            "add",
            Guid.CreateVersion7(),
            "",
            "",
            new() { ["name"] = "Wrong shop", ["phone"] = "0201234567" }
        );
        var refused = await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(edit, owner.Token));
        Assert.Equal(402, refused.Status);
        Assert.Equal("LICENCE_LOCKED", refused.Code);
        using var response = await box.SendAsync(
            HttpMethod.Post,
            "/api/devices/enroll",
            new EnrollRequest(register.Scope.OrgId, "999999", "Till"),
            null
        );
        Assert.Equal((HttpStatusCode)402, response.StatusCode);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM customer WHERE name='Wrong shop'"));
    }
}
