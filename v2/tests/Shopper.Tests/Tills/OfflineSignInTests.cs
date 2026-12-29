using Shopper.Contracts;
using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>T06: a cashier whose day's session ran out signs in again without the server, for eight restricted hours.</summary>
public sealed class OfflineSignInTests
{
    private const string Milo = "6034000120024";

    [Fact]
    public async Task An_expired_cashier_sells_offline_without_a_managers_powers_and_the_box_takes_it_all()
    {
        await using var shop = await OfflineShop.OpenAsync();
        var (till, yaw) = (shop.Till, shop.Cashier);
        Assert.Equal("SESSION_ENDED", await RefusedAsync(() => till.Counter.ScanAsync(yaw, Milo)));

        var offline = await SignInAsync(till);
        Assert.NotEqual(yaw.Session.Id, offline.Session.Id);
        Assert.Equal($"{yaw.Session.Token}.{offline.Session.Id}", offline.Session.Token);
        Assert.Equal(TimeSpan.FromHours(8), offline.Session.ExpiresAt - offline.Session.IssuedAt);
        string[] withheld =
        [
            "refund.approve",
            "register.settings",
            "sale.discount",
            "sale.price_override",
            "sale.void",
            "shift.approve",
        ];
        Assert.Equal(yaw.Session.Permissions.Except(withheld), offline.Session.Permissions);
        Assert.True(yaw.May(Permissions.ShopSettings) && offline.May(Permissions.WriteStock));
        var settings = await till.Till.Settings.ReadAsync();
        Assert.Equal(
            "FORBIDDEN",
            await RefusedAsync(() => till.Till.Settings.SaveAsync(offline, settings.Value, settings.Revision))
        );

        Assert.NotNull((await till.SellAsync(offline, Milo, 1_000_000)).Receipt);
        var product = Guid.Parse(await shop.Database.OneAsync("SELECT id FROM product WHERE sku = 'MILO-400'"));
        await till.Till.Stock.ReceiveAsync(offline, [(product, 2_000)]);
        await till.RestartAsync();
        Assert.Equal("OFFLINE", await RefusedAsync(() => till.Counter.AccountAsync(offline, product)));

        await shop.Box.StartAsync();
        // The first live request brings the session along, before anything was uploaded.
        Assert.Empty(await till.Till.Client.UnusedMomoAsync(offline.Session.Token));
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal(
            $"{offline.Session.Id}|{yaw.Session.Id}",
            await shop.Database.OneAsync(
                "SELECT concat_ws('|', s.session_id, c.parent_session_id) FROM sale s JOIN cashier_session c ON c.id = s.session_id"
            )
        );
        Assert.Equal("1", await shop.Database.OneAsync("SELECT count(*) FROM stock_document"));
        Assert.Equal("0", await shop.Database.OneAsync("SELECT sum(amount) FROM journal_line"));

        // Changing the shop's prices takes a sign-in the server made itself.
        var change = new SetPriceRequest(700_000, "New delivery");
        var refused = await Assert.ThrowsAsync<ServerRefused>(() =>
            till.Till.Client.SetPriceAsync(product, change, offline.Session.Token)
        );
        Assert.Equal((401, "INVALID_SESSION"), (refused.Status, refused.Code));
        var online = await SignInAsync(till);
        Assert.True(online.May(Permissions.ApproveRefund));
        await till.Till.Client.SetPriceAsync(product, change, online.Session.Token);
    }

    [Fact]
    public async Task The_first_upload_brings_the_session_and_a_restored_box_is_told_again()
    {
        await using var shop = await OfflineShop.OpenAsync();
        var till = shop.Till;
        await shop.Database.BackUpAsync();
        Assert.NotNull((await till.SellAsync(await SignInAsync(till), Milo, 1_000_000)).Receipt);
        await shop.Box.StartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal("1", await shop.Database.OneAsync("SELECT count(*) FROM sale"));

        await shop.Box.KillAsync();
        await shop.Database.RestoreAsync();
        await shop.Box.StartAsync();
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal("1", await shop.Database.OneAsync("SELECT count(*) FROM sale"));
    }

    [Fact]
    public async Task An_offline_session_ends_after_eight_hours_and_the_pin_after_seven_days()
    {
        await using var shop = await OfflineShop.OpenAsync();
        var till = shop.Till;
        var offline = await SignInAsync(till);
        await till.RestartAsync(() => DateTimeOffset.UtcNow.AddHours(7.9));
        await till.Counter.ScanAsync(offline, Milo);
        await till.RestartAsync(() => DateTimeOffset.UtcNow.AddHours(8));
        Assert.Equal("SESSION_ENDED", await RefusedAsync(() => till.Counter.ScanAsync(offline, Milo)));

        await till.RestartAsync(() => DateTimeOffset.UtcNow.AddDays(6.9));
        await till.Counter.ScanAsync(await SignInAsync(till), Milo);
        await till.RestartAsync(() => DateTimeOffset.UtcNow.AddDays(7).AddMinutes(1));
        Assert.Equal("OFFLINE", await RefusedAsync(() => SignInAsync(till)));
        // A PIN that is not judged is not counted as wrong either.
        Assert.Equal("OFFLINE", await RefusedAsync(() => SignInAsync(till, "9999")));
        Assert.Equal("0", await AttemptsAsync(till));
        await till.RestartAsync();
        await shop.Box.StartAsync();
        Assert.True((await SignInAsync(till)).May(Permissions.ShopSettings));
    }

    [Fact]
    public async Task Wrong_pins_typed_at_once_are_all_counted_and_open_no_session()
    {
        await using var shop = await OfflineShop.OpenAsync();
        var till = shop.Till;
        var codes = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RefusedAsync(() => SignInAsync(till, "9999"))));
        Assert.All(codes, code => Assert.Equal("SIGN_IN", code));
        Assert.Equal("5", await AttemptsAsync(till));
        Assert.Equal("SIGN_IN_LOCKED", await RefusedAsync(() => SignInAsync(till)));
        Assert.Equal("1", await till.OneAsync("SELECT count(*) FROM host_session"));

        // What v1 kept is of a password, which no PIN can match: it needs the server, and counts nothing.
        await till.Till.Store.WriteAsync(db =>
            TestTill.Rows(db, "UPDATE till_staff SET attempts = 0, locked_until = NULL, verifier = 'scrypt$16384$8$1$AA==$AA=='")
        );
        Assert.Equal("OFFLINE", await RefusedAsync(() => SignInAsync(till)));
        Assert.Equal("0", await AttemptsAsync(till));
    }

    [Theory]
    [InlineData("UPDATE cashier_session SET revoked_at = now()")]
    [InlineData("DELETE FROM role_permission WHERE permission_id IN (SELECT id FROM permission WHERE code = 'sale.create')")]
    public async Task A_sale_made_after_the_right_was_taken_away_is_refused_and_kept_on_the_till(string change)
    {
        await using var shop = await OfflineShop.OpenAsync();
        var till = shop.Till;
        Assert.NotNull((await till.SellAsync(await SignInAsync(till), Milo, 1_000_000)).Receipt);
        await shop.Database.RunAsync(change);
        await shop.Box.StartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 1), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.StartsWith("INVALID_SESSION", await till.OneAsync("SELECT blocked_reason FROM outbox"));
        Assert.Equal("0", await shop.Database.OneAsync("SELECT count(*) FROM sale"));
        Assert.Equal("1", await shop.Database.OneAsync("SELECT count(*) FROM cashier_session"));
    }

    private static Task<Cashier> SignInAsync(TestTill till, string pin = "1357") => till.SignInAsync("Yaw Boateng", pin);

    private static Task<string> AttemptsAsync(TestTill till) => till.OneAsync("SELECT attempts FROM till_staff");

    private static async Task<string> RefusedAsync(Func<Task> attempt) => (await Assert.ThrowsAsync<RuleException>(attempt)).Code;
}
