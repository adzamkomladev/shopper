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
        await using var host = await Box.StartHostAsync(db, "aster");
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
        await db.RunAsync("UPDATE org SET name = 'New Makola' WHERE slug = 'makola'");
        var changed = await host.Http.GetStringAsync(path);
        Assert.Contains("New Makola", changed);
        Assert.DoesNotContain(heading, changed);
        await Until.TrueAsync(async () => (await host.Http.GetStringAsync(path)).Contains(heading), () => host.Log);
        Assert.Contains("New Makola</", await host.Http.GetStringAsync(path));
    }

    [Fact]
    public async Task Only_the_fifty_busiest_anonymous_shops_have_HTML_before_the_first_document_visit()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        await db.RunAsync(
            """
            INSERT INTO org(name, slug) SELECT 'Market ' || i, 'market' || i FROM generate_series(1, 50) i;
            INSERT INTO store(org_id, name) SELECT id, name FROM org WHERE slug LIKE 'market%';
            INSERT INTO branch(org_id, store_id, name) SELECT org_id, id, name FROM store
              WHERE org_id IN (SELECT id FROM org WHERE slug LIKE 'market%');
            """
        );
        await using var host = await Box.StartHostAsync(db, "aster");
        await ReadyAsync(host);

        // Inertia JSON visits never populate the HTML cache. Only the background worker can do that here.
        var home = await host.Http.GetStringAsync("/");
        const string marker = """<script data-page="app" type="application/json">""";
        var start = home.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        using var page = System.Text.Json.JsonDocument.Parse(
            home[start..home.IndexOf("</script>", start, StringComparison.Ordinal)]
        );
        var version = page.RootElement.GetProperty("version").GetString();

        async Task Visit(string path, string? cookie = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Inertia", "true");
            request.Headers.Add("X-Inertia-Version", version);
            request.Headers.Add("X-Requested-With", "XMLHttpRequest");
            if (cookie is not null)
                request.Headers.Add("Cookie", cookie);
            using var response = await host.Http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        }

        var product = $"/shop/makola/products/{await shop.ProductAsync("MILO-400")}";
        await Visit(product);
        await Visit(product);
        for (var i = 2; i <= 50; i++)
        {
            await Visit($"/shop/market{i}");
            await Visit($"/shop/market{i}");
        }
        await Visit("/shop/market1");
        await Visit("/shop/market1", "shop-session=expired");
        await Visit("/shop/market1", "shop-basket=unreadable");
        await Visit("/shop/market1?q=tea");

        // Probing a shop would itself fill its cache. Wait for the ranking pass before observing each URL once.
        await Until.TrueAsync(
            async () =>
            {
                using var status = await host.Http.GetAsync("/health/ssr");
                return status.Headers.TryGetValues("X-Shopper-Popular-Shops", out var counts) && counts.Single() == "50";
            },
            () => host.Log,
            100
        );
        const string heading = "All products</h1>";
        Assert.Contains(heading, await host.Http.GetStringAsync("/shop/makola"));
        for (var i = 2; i <= 50; i++)
            Assert.Contains(heading, await host.Http.GetStringAsync($"/shop/market{i}"));
        Assert.DoesNotContain(heading, await host.Http.GetStringAsync("/shop/market1"));
    }
}
