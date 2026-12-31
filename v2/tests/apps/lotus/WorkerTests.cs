using Shopper.Contracts;
using Shopper.Tests.Support;

namespace Shopper.Tests.Hosted;

public sealed class WorkerTests
{
    [Fact]
    public async Task Queued_changes_cross_the_worker_and_live_service_while_the_api_stays_up()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(db);
        var yaw = await register.SignInAsync(shop, db, "Yaw Boateng", "1357");
        var product = await db.OneAsync("SELECT id FROM product WHERE sku = 'MILO-400'");
        await using var api = await Box.StartHostAsync(db, "poppy");
        await using var live = await Box.StartHostAsync(db, "violet");
        var (hub, heard) = await live.ListenAsync(register);
        await using var connection = hub;
        var response = await api.SendAsync(
            HttpMethod.Post,
            $"/api/prices/{product}",
            new SetPriceRequest(700_000, "New delivery"),
            register,
            yaw.Token
        );
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.Empty(heard);
        await using var worker = await Box.StartHostAsync(db, "lotus");
        await Until.TrueAsync(
            () => Task.FromResult(heard.Any(signal => signal.Topic == "catalogue" && signal.StoreId == register.Scope.StoreId)),
            () => worker.Log + live.Log
        );
        await worker.KillAsync();
        await live.KillAsync();
        Assert.StartsWith("ok ", await api.Http.GetStringAsync("/health"));
    }
}
