using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class LiveRegisterTests
{
    [Fact]
    public async Task A_revoked_till_is_refused_before_it_can_negotiate_a_live_socket()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        const string negotiate = "/hubs/store/negotiate?negotiateVersion=1";
        using var connected = await box.SendAsync(HttpMethod.Post, negotiate, null, register);
        connected.EnsureSuccessStatusCode();
        await database.RunAsync("UPDATE device_credential SET revoked_at=now()");
        using var refused = await box.SendAsync(HttpMethod.Post, negotiate, null, register);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.DoesNotContain("connectionToken", await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Reconnecting_replaces_the_old_listener_and_another_shop_cannot_subscribe()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var manager = await register.SignInAsync(shop, database, "Yaw Boateng", "1357");
        var product = await database.OneAsync("SELECT id FROM product WHERE sku = 'MILO-400'");
        var other = await OtherShopAsync(database, shop);
        await using var box = await Box.StartAsync(database);
        var (stranger, away) = await box.ListenAsync(other);
        await using var otherShop = stranger;
        await Assert.ThrowsAsync<HubException>(() => stranger.InvokeAsync("Subscribe", register.Scope.StoreId));
        var (first, original) = await box.ListenAsync(register);
        await using var old = first;
        // A refused call also proves the server has finished authenticating and registering this socket.
        await Assert.ThrowsAsync<HubException>(() => first.InvokeAsync("Subscribe", other.Scope.StoreId));
        await ChangeAsync(700_000, original, 1);

        var (second, latest) = await box.ListenAsync(register);
        await using var current = second;
        await Assert.ThrowsAsync<HubException>(() => second.InvokeAsync("Subscribe", other.Scope.StoreId));
        await ChangeAsync(710_000, latest, 1);
        await old.StopAsync();
        Assert.Single(original);

        // A late disconnect from the first socket must not remove its replacement.
        await ChangeAsync(720_000, latest, 2);
        Assert.True(latest[0].Head < latest[1].Head);
        Assert.All(latest, signal => Assert.Equal(register.Scope.StoreId, signal.StoreId));
        await stranger.StopAsync();
        Assert.Empty(away);

        async Task ChangeAsync(long amount, List<StoreSignal> heard, int count)
        {
            var response = await box.SendAsync(
                HttpMethod.Post,
                $"/api/prices/{product}",
                new SetPriceRequest(amount, "New delivery"),
                register,
                manager.Token
            );
            response.EnsureSuccessStatusCode();
            await Until.TrueAsync(() => Task.FromResult(heard.Count >= count), () => box.Log);
        }
    }

    private static async Task<DemoRegister> OtherShopAsync(Database database, Shop shop)
    {
        var org = Guid.CreateVersion7();
        var store = Guid.CreateVersion7();
        var branch = Guid.CreateVersion7();
        await database.RunAsync(
            $"""
            INSERT INTO org (id, name) VALUES ('{org}', 'Osu');
            INSERT INTO store (id, org_id, name) VALUES ('{store}', '{org}', 'Oxford Street');
            INSERT INTO branch (id, org_id, store_id, name) VALUES ('{branch}', '{org}', '{store}', 'Osu');
            """
        );
        var enrollment = new Enrollment(shop.Commands);
        var code = await enrollment.IssueAsync(new CommandContext(org, "test"), branch, default);
        var (device, _, _) = await enrollment.ConsumeAsync(new EnrollRequest(org, code.Code, "Osu till"), "test", false, default);
        return new DemoRegister(new RegisterScope(org, device!.DeviceId, branch, store), device.DeviceToken, device.ReceiptCodes);
    }
}
