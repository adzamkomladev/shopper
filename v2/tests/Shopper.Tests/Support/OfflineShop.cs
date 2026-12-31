using Shopper.Desktop.Selling;

namespace Shopper.Tests.Support;

/// <summary>A manager signed in and opened a shift nine hours ago. Now their session is over and the box is down.</summary>
public sealed class OfflineShop(Database database, Box box, TestTill till, Cashier cashier) : IAsyncDisposable
{
    public Database Database => database;
    public Box Box => box;
    public TestTill Till => till;
    public Cashier Cashier => cashier;

    public static async Task<OfflineShop> OpenAsync()
    {
        var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        var box = await Box.StartAsync(database);
        var till = await TestTill.EnrolAsync(box, database, shop);
        var cashier = await till.ReadyAsync("Yaw Boateng", "1357");
        await box.KillAsync();
        await database.RunAsync(
            "UPDATE cashier_session SET issued_at = issued_at - interval '9 hours', expires_at = expires_at - interval '9 hours'"
        );
        await till.Till.Store.WriteAsync(db =>
            TestTill.Rows(
                db,
                """
                UPDATE host_session SET issued_at = strftime('%Y-%m-%dT%H:%M:%fZ', issued_at, '-9 hours'),
                  expires_at = strftime('%Y-%m-%dT%H:%M:%fZ', expires_at, '-9 hours')
                """
            )
        );
        var session = cashier.Session;
        var old = session with { IssuedAt = session.IssuedAt.AddHours(-9), ExpiresAt = session.ExpiresAt.AddHours(-9) };
        return new OfflineShop(database, box, till, new Cashier(old));
    }

    public async ValueTask DisposeAsync()
    {
        await till.DisposeAsync();
        await box.DisposeAsync();
        await database.DisposeAsync();
    }
}
