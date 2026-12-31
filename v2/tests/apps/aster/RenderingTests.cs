using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class RenderingTests
{
    [Fact]
    public async Task Aster_renders_the_marketplace_in_the_host_before_hydration()
    {
        await using var database = await Database.EmptyAsync();
        await OnlineShop.OpenAsync(database);
        await using var aster = await Box.StartHostAsync(database, "aster");
        await ReadyAsync(aster);
        var html = await aster.Http.GetStringAsync("/");
        Assert.Contains("Shop online with Shopper</h1>", html);
        Assert.Contains("Makola Fresh Market</", html);
        Assert.Contains("GH₵ 68.90", await aster.Http.GetStringAsync("/shop/makola?q=Milo"));
    }

    private static Task ReadyAsync(Box host) =>
        Until.TrueAsync(
            async () =>
            {
                using var response = await host.Http.GetAsync("/health/ssr");
                return response.IsSuccessStatusCode;
            },
            () => host.Log
        );

    [Fact]
    public async Task Anonymous_products_render_behind_and_changed_data_gets_a_new_render()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        await using var host = await Box.StartHostAsync(db, "aster", new() { ["SHOPPER_SSR_PREWARM"] = "/shop/makola" });
        await ReadyAsync(host);
        var path = $"/shop/makola/products/{await shop.ProductAsync("MILO-400")}";
        const string heading = "Milo tin 400 g</h1>";

        foreach (var cookie in new[] { "shop-session=expired", "shop-basket=unreadable" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("Cookie", cookie);
            using var response = await host.Http.SendAsync(request);
            Assert.Contains(heading, await response.Content.ReadAsStringAsync());
        }

        Assert.DoesNotContain(heading, await host.Http.GetStringAsync(path));
        await Until.TrueAsync(async () => (await host.Http.GetStringAsync(path)).Contains(heading), () => host.Log);
        Assert.Contains("All products</h1>", await host.Http.GetStringAsync("/shop/makola"));
        await db.RunAsync("UPDATE org SET name = 'New Makola' WHERE slug = 'makola'");
        var changed = await host.Http.GetStringAsync(path);
        Assert.Contains("New Makola", changed);
        Assert.DoesNotContain(heading, changed);
        await Until.TrueAsync(async () => (await host.Http.GetStringAsync(path)).Contains(heading), () => host.Log);
        Assert.Contains("New Makola</", await host.Http.GetStringAsync(path));
    }
}
