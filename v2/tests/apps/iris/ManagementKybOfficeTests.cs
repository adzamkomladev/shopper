using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementKybOfficeTests
{
    [Fact]
    public async Task Without_a_separate_platform_office_business_verification_is_status_only()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        using var provider = new FakePaystack();
        provider.Answers["/bank"] = () =>
            (200, """{"status":true,"data":[{"code":"030100","name":"Example Bank","active":true}]}""");
        await using var box = await Box.StartAsync(database, provider.Address);
        using var bucket = new OfficeBucket(box);
        await box.KillAsync();
        await box.StartAsync();
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        await Assert.ThrowsAsync<ServerRefused>(() => client.UploadKybAsync("%PDF-1.4 document"u8.ToArray(), owner.Token));
        var view = await client.DeskAsync("kyb", "", "", 0, owner.Token);
        Assert.DoesNotContain(view.Actions, action => action.Key is "draft" or "submit");
        Assert.DoesNotContain(view.Rows.SelectMany(row => row.Actions), action =>
            action.Key is "draft" or "submit" or "director" or "send"
        );
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("kyb", "submit", Guid.CreateVersion7(), "", "", new()), owner.Token)
        );
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM kyb_case WHERE status<>'draft'"));
    }

    [Fact]
    public async Task Configured_office_without_an_active_reviewer_is_status_only()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        var office = await Office.CreateAsync(database);
        await database.RunAsync($"UPDATE member SET deactivated_at=now() WHERE org_id='{office}'");
        using var provider = new FakePaystack();
        provider.Answers["/bank"] = () =>
            (200, """{"status":true,"data":[{"code":"030100","name":"Example Bank","active":true}]}""");
        await using var box = await Box.StartAsync(database, provider.Address);
        using var bucket = new OfficeBucket(box);
        await box.KillAsync();
        box.Settings["SHOPPER_PLATFORM_ORG"] = office.ToString();
        await box.StartAsync();
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        await Assert.ThrowsAsync<ServerRefused>(() => client.UploadKybAsync("%PDF-1.4 document"u8.ToArray(), owner.Token));
        var view = await client.DeskAsync("kyb", "", "", 0, owner.Token);
        Assert.DoesNotContain(view.Actions, action => action.Key is "draft" or "submit");
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("kyb", "submit", Guid.CreateVersion7(), "", "", new()), owner.Token)
        );
    }
}
