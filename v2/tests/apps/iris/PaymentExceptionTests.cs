using System.Net;
using System.Text.RegularExpressions;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed partial class PaymentExceptionTests
{
    private const string Path = "/manage/payments";
    private static readonly TimeSpan Ended = TimeSpan.FromHours(-1);

    [Fact]
    public async Task Refunds_and_unanswered_charges_are_listed_without_customer_or_provider_details()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        await using var box = await Box.StartAsync(db);
        var ended = await orders.PlaceAsync(Ended);
        var held = await orders.PlaceAsync(TimeSpan.FromHours(1));

        var due = await PayAsync(db, ended, "confirmed", "hubtel");
        var failed = await PayAsync(db, ended, "confirmed");
        var requested = await PayAsync(db, ended, "confirmed");
        var waiting = await PayAsync(db, ended, "confirmed");
        var returned = await PayAsync(db, ended, "confirmed");
        await RefundAsync(db, due, "refund_due");
        await RefundAsync(db, failed, "failed", "refund-43");
        await RefundAsync(db, requested, "requested");
        await RefundAsync(db, waiting, "pending");
        await RefundAsync(db, returned, "processed");
        var replaced = await PayAsync(db, ended, "expired");
        var unanswered = await PayAsync(db, ended, "otp");
        var refused = await PayAsync(db, ended, "expired");
        await db.RunAsync(
            $"""
            INSERT INTO payment_event (org_id,provider,key,reference,kind)
            SELECT org_id,provider,'charge.failed:'||id,id::text,'charge.failed' FROM order_payment WHERE id='{refused}'
            """
        );
        var known = await PayAsync(db, ended, "failed");
        var open = await PayAsync(db, held, "pending");

        using var owner = await SignInAsync(box, "ama@makola.test", "makola-owner");
        var page = await owner.ReadAsync(Path);
        Assert.Contains("\"component\":\"payments\"", page);
        Assert.Contains("\"mayReconcile\":true", page);
        Assert.All([due, failed, requested, waiting, replaced, unanswered], id => Assert.Contains(id, page));
        Assert.All([returned, refused, known, open], id => Assert.DoesNotContain(id, page));
        Assert.All(["refund-43", "Makola Junction", "\"provider\":\"hubtel\"", "\"amount\":689000"], s =>
            Assert.Contains(s, page)
        );
        Assert.All(["Esi", "0241234567", "RAW-REASON", "checkout.example"], s => Assert.DoesNotContain(s, page));
        // What staff must act on comes before what is still moving, and refunds before charges.
        Assert.True(page.IndexOf(failed, StringComparison.Ordinal) < page.IndexOf(requested, StringComparison.Ordinal));
        Assert.True(page.IndexOf(waiting, StringComparison.Ordinal) < page.IndexOf(replaced, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Only_reconcilers_see_the_list_and_only_for_their_shop_and_branches()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        await using var box = await Box.StartAsync(db);
        var refund = await PayAsync(db, await orders.PlaceAsync(Ended), "confirmed");
        await RefundAsync(db, refund, "failed");
        var charge = await PayAsync(db, await orders.PlaceAsync(Ended), "expired");
        var foreign = await ForeignAsync(db);

        using var stranger = new Browser(box.Address);
        Assert.Equal(HttpStatusCode.Redirect, await stranger.StatusAsync(Path));
        using var cashier = await SignInAsync(box, "efua@makola.test", "makola-cashier");
        Assert.Equal(HttpStatusCode.Forbidden, await cashier.StatusAsync(Path));

        using var yaw = await SignInAsync(box, "yaw@makola.test", "makola-manager");
        var page = await yaw.ReadAsync(Path);
        Assert.All([refund, charge], id => Assert.Contains(id, page));
        Assert.DoesNotContain(foreign, page);
        await db.RunAsync(
            """
            INSERT INTO branch (org_id, store_id, name, code)
            SELECT org_id, store_id, 'Kaneshie', 'BR02' FROM branch WHERE name = 'Makola Junction';
            INSERT INTO member_branch (org_id, member_id, branch_id)
            SELECT m.org_id, m.id, b.id FROM member m JOIN "user" u ON u.id = m.user_id, branch b
            WHERE u.name = 'Yaw Boateng' AND b.name = 'Kaneshie';
            """
        );
        page = await yaw.ReadAsync(Path);
        Assert.All([refund, charge], id => Assert.DoesNotContain(id, page));
        await db.RevokeAsync("payment.reconcile");
        Assert.Equal(HttpStatusCode.Forbidden, await yaw.StatusAsync(Path));
    }

    [Fact]
    public async Task A_long_list_is_read_fifty_at_a_time()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        await using var box = await Box.StartAsync(db);
        var order = await orders.PlaceAsync(Ended);
        for (var i = 0; i < 51; i++)
            await PayAsync(db, order, "expired");
        using var owner = await SignInAsync(box, "ama@makola.test", "makola-owner");
        var first = await owner.ReadAsync(Path);
        var second = await owner.ReadAsync($"{Path}?page=2");
        Assert.Equal((50, 1), (Rows(first).Count, Rows(second).Count));
        Assert.Empty(Rows(first).Intersect(Rows(second)));
        Assert.Contains("\"next\":true", first);
        Assert.Contains("\"next\":false", second);
        Assert.Equal(50, Rows(await owner.ReadAsync($"{Path}?page=-4")).Count);
    }

    /// <summary>Two refunds owed by hand so the browser test can tell their forms apart.</summary>
    internal static async Task SeedAsync(Database db, Guid org)
    {
        var orders = new OnlineOrders(db, new Shop(db), new(org, "test"));
        foreach (var number in new[] { 9001, 9002 })
        {
            var order = await orders.PlaceAsync(Ended);
            await db.RunAsync($"UPDATE online_order SET inbox_cursor={number} WHERE id='{order}'");
            await RefundAsync(db, await PayAsync(db, order, "confirmed", "hubtel"), "refund_due");
        }
    }

    private static List<string> Rows(string page) =>
        Regex.Matches(page, "\"reference\":\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();

    private static async Task<string> PayAsync(Database db, Guid order, string status, string provider = "paystack")
    {
        var id = Guid.CreateVersion7().ToString();
        await db.RunAsync(
            $"""
            INSERT INTO order_payment (id,org_id,order_id,provider,method,network,phone,amount,status,failure_reason,checkout_url,confirmed_at)
            SELECT '{id}',org_id,id,'{provider}','momo','mtn','0241234567',689000,'{status}','RAW-REASON','https://checkout.example/x',
              CASE WHEN '{status}'='confirmed' THEN now() END FROM online_order WHERE id='{order}'
            """
        );
        return id;
    }

    private static Task RefundAsync(Database db, string payment, string status, string? reference = null) =>
        db.RunAsync(
            $"""
            INSERT INTO order_refund (org_id,order_payment_id,amount,reason,status,provider_reference,failure_reason)
            SELECT org_id,id,amount,'late_payment','{status}',nullif('{reference}',''),'RAW-REASON' FROM order_payment WHERE id='{payment}'
            """
        );

    /// <summary>The same stale charge in somebody else's shop.</summary>
    private static async Task<string> ForeignAsync(Database db)
    {
        var order = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            WITH o AS (INSERT INTO org (name,slug) VALUES ('Other shop','other') RETURNING id),
              s AS (INSERT INTO store (org_id,name) SELECT id,'Other' FROM o RETURNING id,org_id),
              b AS (INSERT INTO branch (org_id,store_id,name) SELECT org_id,id,'Osu' FROM s RETURNING id,org_id,store_id)
            INSERT INTO online_order (id,org_id,store_id,branch_id,inbox_cursor,fulfilment,slot_start,slot_end,
              customer_name,customer_phone,base,vat,nhil,getfund,covid,gross,hold_expires_at)
            SELECT '{order}',org_id,store_id,id,1,'pickup',now(),now()+interval '1 hour','Kojo','0241234568',0,0,0,0,0,0,
              now()-interval '1 hour' FROM b
            """
        );
        return await PayAsync(db, order, "expired");
    }

    private static async Task<Browser> SignInAsync(Box box, string email, string password)
    {
        var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email, password });
        return browser;
    }
}
