using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Shopper.Application.Orders;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ShopReviewTests
{
    [Fact]
    public async Task One_review_per_completed_order_with_the_checkout_key_or_the_v1_texted_link()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var order = await shop.PlaceAsync(basket);
        var second = await shop.BasketAsync(("MILO-400", 1000));
        var other = await shop.PlaceAsync(second);
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(db);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        var path = $"/shop/makola/orders/{order}";
        var after = DateTimeOffset.UtcNow.AddDays(1);
        var link = Sign(shop.Context.OrgId, order, after);
        var form = new
        {
            review = link,
            rating = 5,
            comment = "Everything was fresh.",
        };
        await guest.PostAsync(path + "/review", form);
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM order_review"));
        await db.RunAsync("UPDATE online_order SET status='completed',completed_at=now()-interval '3 days'");
        Assert.Equal(HttpStatusCode.NotFound, await guest.StatusAsync($"{path}?r={link}x"));
        Assert.Equal(HttpStatusCode.NotFound, await guest.StatusAsync($"/shop/makola/orders/{other}?r={link}"));
        Assert.Equal(
            HttpStatusCode.NotFound,
            await guest.StatusAsync($"{path}?r={Sign(shop.Context.OrgId, order, after.AddDays(-2))}")
        );
        var page = await guest.ReadAsync($"{path}?r={link}");
        Assert.DoesNotContain(basket.Key.ToString(), page);
        Assert.Contains("\"reviewable\":true", page);
        await guest.PostAsync(path + "/review", form with { review = link + "x" });
        await guest.PostAsync(path + "/review", form with { rating = 6 });
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM order_review"));
        await guest.PostAsync(path + "/review", form);
        await guest.PostAsync(path + "/review", form with { rating = 1 });
        await guest.PostAsync(
            $"/shop/makola/orders/{other}/review",
            new
            {
                key = second.Key,
                rating = 3,
                comment = "Call 024 222 3344",
            }
        );
        await Until.TrueAsync(
            async () => await db.OneAsync("SELECT count(*) FROM order_review WHERE status IN ('published','flagged')") == "2",
            () => box.Log
        );
        var home = await guest.ReadAsync("/shop/makola");
        Assert.Contains("Everything was fresh.", home);
        Assert.DoesNotContain("Call 024", home);
        Assert.Equal("5", await db.OneAsync("SELECT rating FROM order_review WHERE status='published'"));
        Assert.DoesNotContain(link, await db.OneAsync("SELECT string_agg(payload::text,'') FROM audit_log"));
    }

    [Fact]
    public async Task The_review_workflow_texts_a_link_only_after_the_two_day_wait()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var order = await shop.PlaceAsync(await shop.BasketAsync(("MILO-400", 1000)));
        await db.RunAsync(
            "UPDATE online_order SET status='completed',completed_at=now()-interval '48 hours'+interval '5 seconds'"
        );
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(db);
        await using var aster = Box.CreateHost(db, "aster");
        box.Settings["SHOPPER_STOREFRONT_ORIGIN"] = aster.Address.ToString();
        ShopAccountTests.Texts(box, provider);
        await SignupTests.EnableAsync(box, provider);
        aster.CopySettingsFrom(box);
        await aster.StartAsync();
        using var producer = new JobProducer(db);
        var flow = new OrderReviewFlow(producer.Commands);
        await flow.StartAsync(shop.Context, order, default);
        await flow.StartAsync(shop.Context, order, default);
        await Until.TrueAsync(
            async () =>
                await db.OneAsync("SELECT count(*) FROM online_order WHERE review_asked_at>=completed_at+interval '48 hours'")
                == "1",
            () => box.Log,
            15
        );
        var asked = Assert.Single(provider.Asked, a => a.Path == ShopAccountTests.Send);
        var link = new Uri(
            ((string)asked.Body!["message"]!).Split(' ').Single(w => w.StartsWith("http", StringComparison.Ordinal))
        );
        Assert.Equal(aster.Address.Authority, link.Authority);
        Assert.Equal($"/shop/makola/orders/{order}", link.AbsolutePath);
        Assert.Contains("\"reviewable\":true", await aster.Http.GetStringAsync(link));
    }

    private static string Sign(Guid orgId, Guid orderId, DateTimeOffset at)
    {
        var body = Base64Url.EncodeToString(
            JsonSerializer.SerializeToUtf8Bytes(
                new
                {
                    orgId,
                    orderId,
                    exp = at.ToUnixTimeMilliseconds(),
                }
            )
        );
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(SignupTests.Secret), Encoding.ASCII.GetBytes(body));
        return $"{body}.{Convert.ToHexStringLower(hash)}";
    }

    [Fact]
    public async Task Only_a_listed_products_verified_photo_is_public_and_a_replacement_cannot_change_its_bytes()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var id = Guid.CreateVersion7();
        var org = shop.Context.OrgId;
        var bytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="
        );
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await db.RunAsync(
            $"""
            INSERT INTO asset(org_id,id,purpose,visibility,bucket,key,file_name,content_type,size_bytes,sha256,verified_sha256)
            VALUES ('{org}','{id}','product_image','private','receipts','images/milo.png','private-file.png','image/png',
              {bytes.Length},'{hash}','{hash}')
            """
        );
        await using var box = Box.CreateHost(db, "aster");
        using var bucket = new ReceiptBucket(box, "auto");
        bucket.Put($"/receipts/{org}/images/milo.png", bytes);
        await box.StartAsync();
        var path = $"/shop/makola/images/{id}";
        Assert.Equal(HttpStatusCode.NotFound, (await box.Http.GetAsync(path)).StatusCode);
        await db.RunAsync($"UPDATE product SET image_asset_id='{id}' WHERE sku='MILO-400'");
        var home = await box.Http.GetStringAsync("/shop/makola?q=Milo");
        Assert.Contains(id.ToString(), home);
        Assert.DoesNotContain("private-file.png", home);
        Assert.Equal(bytes, await box.Http.GetByteArrayAsync(path));
        bucket.Put($"/receipts/{org}/images/milo.png", new byte[bytes.Length]);
        Assert.Equal(HttpStatusCode.NotFound, (await box.Http.GetAsync(path)).StatusCode);
        await db.RunAsync("UPDATE product SET archived_at=now() WHERE sku='MILO-400'");
        bucket.Put($"/receipts/{org}/images/milo.png", bytes);
        Assert.Equal(HttpStatusCode.NotFound, (await box.Http.GetAsync(path)).StatusCode);
    }
}
