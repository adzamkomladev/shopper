using System.Net;
using System.Text.RegularExpressions;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>The public shop over HTTP, as someone with no account and no cookie finds it.</summary>
public sealed partial class ShopPageTests
{
    [Fact]
    public async Task Aster_renders_the_marketplace_in_the_host_before_hydration()
    {
        await using var database = await Database.EmptyAsync();
        await OnlineShop.OpenAsync(database);
        await using var aster = await Box.StartHostAsync(database, "aster");
        await RenderingTests.ReadyAsync(aster);
        var html = await aster.Http.GetStringAsync("/");
        Assert.Contains("Shop online with Shopper</h1>", html);
        Assert.Contains("Makola Fresh Market</", html);
        Assert.Contains("GH₵ 68.90", await aster.Http.GetStringAsync("/shop/makola?q=Milo"));
    }

    [GeneratedRegex("\"attempt\":\"([^\"]+)\"")]
    private static partial Regex Attempt();

    internal static async Task<object> FormAsync(Browser browser, OnlineShop shop, long total) =>
        new
        {
            key = Attempt().Match(await browser.ReadAsync("/shop/makola/checkout")).Groups[1].Value,
            total,
            fulfilment = "pickup",
            slot = await shop.SlotAsync(2),
            name = "Esi Nyarko",
            phone = "024 123 4567",
            email = "",
            address = (object?)null,
        };

    [Fact]
    public async Task Existing_store_links_keep_the_order_key_and_always_go_to_the_configured_origin()
    {
        await using var database = await Database.EmptyAsync();
        await OnlineShop.OpenAsync(database);
        await using var box = await Box.StartHostAsync(database, "aster");
        await box.KillAsync();
        box.Settings["SHOPPER_PUBLIC_ORIGIN"] = "https://portal.example.test";
        box.Settings["SHOPPER_SHOP_URL"] = "https://market.example.test";
        await box.StartAsync();
        foreach (
            var path in (string[])
                ["/makola", "/makola?q=rice%20flour", $"/makola/orders/{Guid.CreateVersion7()}?t={Guid.NewGuid()}"]
        )
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Host = "market.example.test";
            using var reply = await box.Http.SendAsync(request);
            Assert.Equal(HttpStatusCode.Found, reply.StatusCode);
            Assert.Equal($"https://portal.example.test/shop{path}", reply.Headers.Location?.AbsoluteUri);
            Assert.True(reply.Headers.CacheControl?.NoStore);
            Assert.Equal("no-referrer", reply.Headers.GetValues("Referrer-Policy").Single());
            Assert.Equal(HttpStatusCode.NotFound, (await box.Http.GetAsync(path)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await box.Http.GetAsync("/shop/makola")).StatusCode);
    }

    [Fact]
    public async Task A_guest_orders_follows_and_cancels_without_an_account()
    {
        await using var database = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        using var stranger = new Browser(aster.Address);

        Assert.Contains("Milo tin 400 g", await guest.ReadAsync("/shop/MAKOLA?q=milo"));
        var milo = await shop.ProductAsync("MILO-400");
        await guest.PostAsync("/shop/makola/cart", new { product = milo, quantity = "2" });
        Assert.Contains("\"total\":1378000", await guest.ReadAsync("/shop/makola/cart"));

        var form = await FormAsync(guest, shop, 1_378_000);
        Assert.Contains("\"status\":\"placed\"", await guest.PostAsync("/shop/makola/orders", form));
        // The answer was lost and the page sends it again: the same order, though the basket is now empty.
        Assert.Contains("\"status\":\"placed\"", await guest.PostAsync("/shop/makola/orders", form));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM online_order WHERE shop_account_id IS NULL"));
        var order = await database.OneAsync("SELECT id FROM online_order");
        var key = form.GetType().GetProperty("key")!.GetValue(form);
        var address = $"/shop/makola/orders/{order}";

        Assert.Contains("Esi Nyarko", await stranger.ReadAsync($"{address}?t={key}"));
        Assert.Equal(HttpStatusCode.NotFound, await stranger.StatusAsync(address));
        Assert.Equal(HttpStatusCode.NotFound, await stranger.StatusAsync($"{address}?t={Guid.NewGuid()}"));
        await stranger.PostAsync($"{address}/cancel", new { key = Guid.NewGuid() });
        Assert.Equal("placed", await database.OneAsync("SELECT status FROM online_order"));
        await Until.TrueAsync(
            async () => await database.OneAsync("SELECT count(*) FROM workflow_run WHERE type = 'online-order'") == "1",
            () => box.Log
        );

        await guest.PostAsync($"{address}/cancel", new { key });
        Assert.Equal("cancelled", await database.OneAsync("SELECT status FROM online_order"));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM stock_hold WHERE released_at IS NULL"));
    }

    [Fact]
    public async Task A_public_page_says_nothing_about_staff_even_in_a_signed_in_browser()
    {
        await using var database = await Database.EmptyAsync();
        await OnlineShop.OpenAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var aster = await box.StartSiblingAsync("aster");
        using var staff = new Browser(box.Address);
        await staff.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        Assert.Contains("Ama Owusu", await staff.ReadAsync("/products"));

        foreach (var page in (string[])["", "/cart", "/checkout"])
        {
            var body = await staff.ReadAsync(new Uri(aster.Address, $"/shop/makola{page}").ToString());
            Assert.Contains("Makola Fresh Market", body);
            Assert.DoesNotContain("Ama Owusu", body);
            Assert.DoesNotContain(await database.OneAsync("SELECT id FROM org"), body);
        }
        Assert.Equal(HttpStatusCode.NotFound, await staff.StatusAsync(new Uri(aster.Address, "/shop/nobody").ToString()));
        Assert.Equal(
            HttpStatusCode.NotFound,
            await staff.StatusAsync(new Uri(aster.Address, $"/shop/makola/products/{Guid.NewGuid()}").ToString())
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            await staff.StatusAsync(new Uri(aster.Address, $"/shop/makola?branch={Guid.NewGuid()}").ToString())
        );
    }

    [Fact]
    public async Task A_damaged_basket_cookie_is_an_empty_basket()
    {
        await using var database = await Database.EmptyAsync();
        await OnlineShop.OpenAsync(database);
        await using var box = await Box.StartHostAsync(database, "aster");
        foreach (var cookie in (string[])["x", "a.b.c", "..", "AAAA.BBBB.CCCC-9999999999999999999"])
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/shop/makola/cart");
            request.Headers.Accept.ParseAdd("text/html");
            request.Headers.Add("Cookie", $"shop-basket={cookie}");
            using var answer = await box.Http.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            Assert.Contains("\"lines\":[]", await answer.Content.ReadAsStringAsync());
        }
    }

    [Theory]
    [InlineData("placed")]
    [InlineData("cancelled")]
    [InlineData("expired")]
    public async Task Reopening_checkout_after_a_lost_reply_keeps_the_order_or_offers_a_fresh_attempt(string status)
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        await using var box = await Box.StartHostAsync(db, "aster");
        using var guest = new Browser(box.Address);
        const string checkout = "/shop/makola/checkout";
        await guest.PostAsync("/shop/makola/cart", new { product = await shop.ProductAsync("MILO-400"), quantity = "2" });
        var key = Guid.Parse(Attempt().Match(await guest.ReadAsync(checkout)).Groups[1].Value);
        // The shop commits, but the reply clearing the basket never reaches the browser.
        var basket = await shop.BasketAsync(("MILO-400", 2000));
        var order = await shop.PlaceAsync(basket with { Key = key });
        if (status == "placed")
        {
            using var reply = await guest.GetAsync(checkout);
            Assert.Equal($"/shop/makola/orders/{order}?t={key}", reply.Headers.Location?.OriginalString);
            Assert.DoesNotContain("Milo tin", await guest.ReadAsync("/shop/makola/cart"));
            return;
        }
        await db.RunAsync(
            $"UPDATE online_order SET status='{status}'; UPDATE stock_hold SET released_at=now(), release_reason='{status}'"
        );
        var fresh = await guest.ReadAsync(checkout);
        Assert.DoesNotContain(key.ToString(), fresh);
        Assert.Contains("Milo tin 400 g", fresh);
        Assert.Equal(Attempt().Match(fresh).Groups[1].Value, Attempt().Match(await guest.ReadAsync(checkout)).Groups[1].Value);
        Assert.Contains(
            "\"status\":\"placed\"",
            await guest.PostAsync("/shop/makola/orders", await FormAsync(guest, shop, 1378000))
        );
        Assert.Equal("2", await db.OneAsync("SELECT count(*) FROM online_order"));
    }

    [Fact]
    public async Task Asking_for_more_than_is_available_does_not_publish_a_branch_stock_count()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        await shop.LeaveAsync("MILO-400", 37000);
        await using var box = await Box.StartHostAsync(db, "aster");
        using var guest = new Browser(box.Address);
        await guest.PostAsync("/shop/makola/cart", new { product = await shop.ProductAsync("MILO-400"), quantity = "100" });
        var page = await guest.ReadAsync("/shop/makola/cart");
        Assert.DoesNotContain("37 left", page);
        Assert.Contains("Choose a smaller quantity", page);
    }
}
