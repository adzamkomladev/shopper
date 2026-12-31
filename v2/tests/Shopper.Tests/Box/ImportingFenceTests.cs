using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ImportingFenceTests
{
    [Fact]
    public async Task An_importing_destination_rejects_management_changes_until_the_handover_is_ready()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var edit = new DeskEdit(
            "customers",
            "add",
            Guid.CreateVersion7(),
            "",
            "",
            new() { ["name"] = "Incoming customer", ["phone"] = "0201234567" }
        );
        await db.RunAsync(
            $"INSERT INTO archive_import(org_id,status,licence_id,manifest,signature) VALUES ('{register.Scope.OrgId}','importing','{Guid.CreateVersion7()}',jsonb_build_object(),'fixture')"
        );
        await box.KillAsync();
        await box.StartAsync();
        var refused = await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(edit, owner.Token));
        Assert.Equal(423, refused.Status);
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM customer WHERE name='Incoming customer'"));
        await db.RunAsync($"UPDATE archive_import SET status='ready' WHERE org_id='{register.Scope.OrgId}'");
        await client.SubmitAsync(edit, owner.Token);
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM customer WHERE name='Incoming customer'"));
    }

    [Fact]
    public async Task Restart_does_not_schedule_billing_while_an_incoming_archive_is_importing()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        using var mail = new FakePaystack();
        await using var box = await Box.StartAsync(db);
        await SignupTests.EnableAsync(box, mail);
        await box.KillAsync();
        await db.RunAsync(
            $"""
            INSERT INTO subscription(org_id,billing_day,next_invoice_on) VALUES ('{register.Scope.OrgId}',1,current_date + 1);
            INSERT INTO archive_import(org_id,status,licence_id,manifest,signature) VALUES ('{register.Scope.OrgId}','importing','{Guid.CreateVersion7()}',jsonb_build_object(),'fixture');
            """
        );
        await box.StartAsync();
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM workflow_run WHERE type='billing'"));
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM invoice"));
        await db.RunAsync($"UPDATE archive_import SET status='ready' WHERE org_id='{register.Scope.OrgId}'");
        await box.KillAsync();
        await box.StartAsync();
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM workflow_run WHERE type='billing'"));
    }
}
