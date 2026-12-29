using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>T06: a box restored from a backup older than today's sign-in still takes what was done in it.</summary>
public sealed class LostSignInTests
{
    private const string Milo = "6034000120024";

    [Fact]
    public async Task Everything_done_since_a_sign_in_the_backup_never_saw_comes_back_once()
    {
        await using var shop = await LostShop.OpenAsync();
        var (database, till, yaw) = (shop.Database, shop.Till, shop.Yaw);
        var receipt = (await till.SellAsync(yaw, Milo, 700_000)).Receipt!;
        var found = await till.Till.Returns.OpenAsync(receipt.SaleId);
        var all = new ReturnedLine(found.Sold.Sale.Lines.Single().Id, 1_000);
        await till.Till.Returns.RefundAsync(yaw, found, new(Guid.CreateVersion7(), [all], TenderKinds.Cash, "Dented"));
        var esi = Assert.Single(await till.Till.Customers.FindAsync(yaw, "0244111222"));
        await till.Till.Accounts.TakeAsync(yaw, esi.Id, TenderKinds.Cash, 500_000);
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product LIMIT 1"));
        await till.Till.Stock.ReceiveAsync(yaw, [(product, 2_500)]);
        await shop.SyncAsync();
        Assert.Equal("1|1|1|1", await HeldAsync());

        await shop.RestoreAsync();
        Assert.Equal("0|0|0|0", await HeldAsync());
        Assert.Equal("0", await shop.SessionsAsync(yaw));
        await shop.SyncAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal("1|1|1|1", await HeldAsync());
        Assert.Equal("1", await shop.SessionsAsync(yaw));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        var restored = $"command = 'cashier.session.restore' AND entity_id = '{yaw.Session.Id}' AND actor_id = '{yaw.UserId}'";
        Assert.Equal("1", await database.OneAsync($"SELECT count(*) FROM audit_log WHERE {restored}"));

        // The key, the grant and the proof stay out of the audit trail and the log.
        var grant = await till.OneAsync($"SELECT session_grant FROM host_session WHERE id = '{yaw.Session.Id}'");
        var key = await database.OneAsync("SELECT key FROM session_key");
        var trail = string.Join('\n', await database.RowsAsync("SELECT to_jsonb(a)::text FROM audit_log a")) + shop.Box.Log;
        foreach (var secret in new[] { key, grant, grant[(grant.LastIndexOf('.') + 1)..], yaw.Session.Token })
            Assert.DoesNotContain(secret, trail);

        Task<string> HeldAsync() =>
            database.OneAsync(
                """
                SELECT concat_ws('|', (SELECT count(*) FROM sale), (SELECT count(*) FROM refund),
                  (SELECT count(*) FROM credit_entry), (SELECT count(*) FROM stock_document))
                """
            );
    }

    [Fact]
    public async Task A_live_request_brings_the_lost_sign_in_with_it()
    {
        await using var shop = await LostShop.OpenAsync();
        await shop.RestoreAsync();
        var refused = await Assert.ThrowsAsync<ServerRefused>(() =>
            shop.Till.Till.Client.MomoAsync("nobody-asked", shop.Yaw.Session.Token, default)
        );
        Assert.NotEqual("INVALID_SESSION", refused.Code);
        Assert.Equal("1", await shop.SessionsAsync(shop.Yaw));
    }

    [Fact]
    public async Task An_offline_session_brings_back_the_lost_sign_in_it_follows_from()
    {
        await using var shop = await LostShop.OpenAsync();
        var (database, till, yaw) = (shop.Database, shop.Till, shop.Yaw);
        await shop.Box.KillAsync();
        // The sign-in was nine hours ago: on the box, on the till and in what the box signed.
        var claims = SignedGrant.Read(
            await till.OneAsync($"SELECT session_grant FROM host_session WHERE id = '{yaw.Session.Id}'")
        );
        var issued = IsoTime.Format(yaw.Session.IssuedAt.AddHours(-9));
        var expires = IsoTime.Format(yaw.Session.ExpiresAt.AddHours(-9));
        (claims["issuedAt"], claims["expiresAt"]) = (issued, expires);
        var grant = SignedGrant.Sign(await database.OneAsync("SELECT key FROM session_key"), claims);
        var times = $"issued_at = '{issued}', expires_at = '{expires}'";
        await database.RunAsync($"UPDATE cashier_session SET {times} WHERE id = '{yaw.Session.Id}'");
        await till.Till.Store.WriteAsync(db =>
            TestTill.Rows(db, $"UPDATE host_session SET {times}, session_grant = '{grant}' WHERE id = '{yaw.Session.Id}'")
        );
        var offline = await till.SignInAsync("Yaw Boateng", "1357");
        Assert.StartsWith($"{yaw.Session.Token}.", offline.Session.Token);
        await till.SellAsync(offline, Milo, 700_000);
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product LIMIT 1"));
        await till.Till.Stock.ReceiveAsync(offline, [(product, 2_500)]);
        await shop.Box.StartAsync();
        await shop.SyncAsync();
        Assert.Equal("1|1", await HeldAsync());

        await shop.RestoreAsync();
        Assert.Equal("0|0", await HeldAsync());
        await shop.SyncAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal("1|1", await HeldAsync());
        Assert.Equal(
            yaw.Session.Id.ToString(),
            await database.OneAsync($"SELECT parent_session_id FROM cashier_session WHERE id = '{offline.Session.Id}'")
        );

        Task<string> HeldAsync() =>
            database.OneAsync("SELECT concat_ws('|', (SELECT count(*) FROM sale), (SELECT count(*) FROM stock_document))");
    }

    /// <summary>Efua signed in, the box was backed up, and only then did Yaw sign in.</summary>
    private sealed record LostShop(Database Database, Box Box, TestTill Till, Cashier Yaw) : IAsyncDisposable
    {
        public static async Task<LostShop> OpenAsync()
        {
            var database = await Database.EmptyAsync();
            var (shop, _) = await DemoRegister.CreateAsync(database);
            var box = await Box.StartAsync(database);
            var till = await TestTill.EnrolAsync(box, database, shop);
            await till.ReadyAsync();
            await box.KillAsync();
            await database.BackUpAsync();
            await box.StartAsync();
            return new LostShop(database, box, till, await till.SignInAsync("Yaw Boateng", "1357"));
        }

        public async Task RestoreAsync()
        {
            await Box.KillAsync();
            await Database.RestoreAsync();
            await Box.StartAsync();
            await Till.RestartAsync();
        }

        /// <summary>Stock waits for the sales ahead of it, so it may take a second round.</summary>
        public async Task SyncAsync()
        {
            await Till.Till.SyncOnceAsync();
            await Till.Till.SyncOnceAsync();
        }

        public Task<string> SessionsAsync(Cashier who) =>
            Database.OneAsync($"SELECT count(*) FROM cashier_session WHERE id = '{who.Session.Id}'");

        public async ValueTask DisposeAsync()
        {
            await Till.DisposeAsync();
            await Box.DisposeAsync();
            await Database.DisposeAsync();
        }
    }
}
