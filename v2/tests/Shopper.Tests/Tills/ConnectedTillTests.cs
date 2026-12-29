using Shopper.Contracts;
using Shopper.Desktop.Sync;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>A native till beside a running box: a new price arrives, and losing the box shows.</summary>
public sealed class ConnectedTillTests
{
    private const string Milo = "6034000120024";

    [Fact]
    public async Task A_managers_new_price_is_on_the_till_moments_later_and_cannot_be_set_offline()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var cashier = await till.ReadyAsync();
        var line = (await till.Counter.ScanAsync(cashier, Milo)).Quote.Lines.Single().Line!;
        Assert.Equal(689_000, line.Tax.UnitPrice);
        till.Till.Connect();
        await Until.TrueAsync(() => Task.FromResult(till.Till.Status.Server == ServerState.Online));
        var change = new SetPriceRequest(700_000, "New delivery");

        var refused = await Assert.ThrowsAsync<ServerRefused>(() =>
            till.Till.Client.SetPriceAsync(line.ProductId, change, cashier.Session.Token, default)
        );
        Assert.Equal(403, refused.Status);
        var yaw = await till.SignInAsync("Yaw Boateng", "1357");
        await till.Till.Client.SetPriceAsync(line.ProductId, change, yaw.Session.Token, default);

        // Nothing on the till asked for it: the box said so over the live connection.
        await Until.TrueAsync(async () => (await till.Counter.ReadAsync(cashier)).Quote.Lines[0].Line!.Tax.UnitPrice == 700_000);

        await box.KillAsync();
        await Assert.ThrowsAsync<ServerUnreachable>(() =>
            till.Till.Client.SetPriceAsync(line.ProductId, change, yaw.Session.Token, default)
        );
        await Until.TrueAsync(() => Task.FromResult(till.Till.Status.Server == ServerState.Offline));
        // A sale goes on, and arrives by itself when the box is back.
        var basket = await till.Counter.ReadAsync(cashier);
        Assert.NotNull((await till.Counter.PayAsync(cashier, basket, TestTill.Cash(1_000_000))).Receipt);
        till.Till.Nudge();
        await Until.TrueAsync(() => Task.FromResult(till.Till.Status.Pending == 1));
        await box.StartAsync();
        await Until.TrueAsync(async () => await database.OneAsync("SELECT count(*) FROM sale") == "1", seconds: 40);
    }

    [Fact]
    public async Task A_box_lost_after_sync_but_before_the_live_handshake_wakes_the_idle_register()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await register.SignInAsync(shop, database, "Efua Mensah", "1234");
        var wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var back = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var connection = new LiveConnection(
            box.Address,
            new ServerTrust(null),
            new DeviceCredential(register.Scope.DeviceId, register.Token),
            () => wake.TrySetResult(),
            () => back.TrySetResult()
        );
        await box.KillAsync();
        connection.Start();
        await wake.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(back.Task.IsCompleted);
        await box.StartAsync();
        await back.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }
}
