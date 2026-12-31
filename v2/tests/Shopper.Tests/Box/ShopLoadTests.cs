using System.Diagnostics;
using Shopper.Application.Archives;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>T23. Exercise the real box worker while two different registers post money over HTTP.</summary>
public sealed class ShopLoadTests
{
    private const int Sales = 20;
    private const int Messages = 6;

    [Fact]
    public async Task Cashiers_the_worker_and_reconnecting_devices_all_make_progress()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(db);
        await db.RunAsync(
            """
            WITH extra AS (
              INSERT INTO product(org_id,sku,name,base_unit,tax_class_id)
              SELECT t.org_id,'LOAD-'||n,'Test pack '||n,'each',t.id FROM tax_class t
              CROSS JOIN generate_series(1,20000-(SELECT count(*)::integer FROM product)) n WHERE t.code='standard'
              RETURNING org_id,id,sku
            ), coded AS (
              INSERT INTO product_barcode(org_id,product_id,code) SELECT org_id,id,sku FROM extra
            )
            INSERT INTO price(org_id,product_id,amount,valid_from) SELECT org_id,id,10000,now() FROM extra;
            ANALYZE product;
            ANALYZE product_barcode;
            ANALYZE price;
            """
        );
        using var mail = new FakePaystack();
        await using var box = await Box.StartAsync(db);
        await SignupTests.EnableAsync(box, mail);
        using var web = new Browser(box.Address);
        await web.RegisterAsync(db, "Browser");
        var boot = Stopwatch.StartNew();
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var cashier = await till.ReadyAsync();

        boot.Stop();
        Assert.Equal("20000", await till.OneAsync("SELECT count(*) FROM product_lookup"));
        using var producer = new JobProducer(db);
        var owner = Guid.Parse(await db.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'"));
        var context = new CommandContext(register.Scope.OrgId, "test") { ActorId = owner };
        var exports = new ArchiveExports(producer.Commands, db.Source);
        var webTimes = new List<long>();
        var desktopTimes = new List<long>();
        var webScans = new List<long>();
        var desktopScans = new List<long>();
        var allocated = new List<long>();
        const string productReads = "SELECT seq_tup_read FROM pg_stat_user_tables WHERE relname='product'";
        var initial = long.Parse(await db.OneAsync(productReads));
        var cpu = box.Process.TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        var work = Task.WhenAll(WebAsync(), DesktopAsync(), ReconnectAsync(), BackgroundAsync());
        var samples = new List<(long Bytes, int Connections, int Active)>();
        while (!work.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(90))
        {
            box.Process.Refresh();
            Assert.False(box.Process.HasExited, box.Log);
            var counts = await db.OneAsync(
                """
                SELECT concat_ws('|',count(*),count(*) FILTER(WHERE state='active'))
                FROM pg_stat_activity WHERE datname=current_database() AND pid<>pg_backend_pid()
                """
            );
            var activity = counts.Split('|').Select(int.Parse).ToArray();
            samples.Add((box.Process.WorkingSet64, activity[0], activity[1]));
            await Task.Delay(50);
        }
        await work.WaitAsync(TimeSpan.FromSeconds(5));
        var elapsed = watch.ElapsedMilliseconds;

        var expected = (Sales * 2).ToString();
        Assert.Equal(expected, await db.OneAsync("SELECT count(*) FROM sale"));
        Assert.Equal(expected, await db.OneAsync("SELECT count(DISTINCT receipt_number) FROM sale"));
        Assert.Equal(expected, await db.OneAsync("SELECT count(*) FROM journal_entry WHERE source='sale'"));
        Assert.Equal(expected, await db.OneAsync("SELECT count(*) FROM stock_movement WHERE reason='sale'"));
        Assert.Empty(await db.RowsAsync("SELECT entry_id FROM journal_line GROUP BY entry_id HAVING sum(amount)<>0"));
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal(Messages, mail.Asked.Count(m => m.Path == "/emails"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM archive_file"));
        Assert.NotEmpty(samples);
        var examined = long.Parse(await db.OneAsync(productReads)) - initial;
        if (Environment.GetEnvironmentVariable("SHOPPER_LOAD_REPORT") is { } path)
            await File.WriteAllTextAsync(
                path,
                $"""
                Box PID {box.Process.Id}. {Sales} browser and {Sales} desktop sales. Elapsed {elapsed} ms.
                Browser scan through receipt p95 {P95(webTimes)} ms. Desktop scan through sync p95 {P95(desktopTimes)} ms.
                Peak RSS {samples.Max(s => s.Bytes)} bytes. Peak database sessions {samples.Max(s =>
                    s.Connections
                )}, active {samples.Max(s => s.Active)}.
                {samples.Count} samples. One inventory export, {Messages} emails, {Messages} hub reconnects.
                20,000 products. Till enrolment through opened shift {boot.ElapsedMilliseconds} ms. Box CPU {(box.Process.TotalProcessorTime-cpu).TotalMilliseconds:N0} ms.
                Scan through basket p95 in ms. Browser HTTP {P95(webScans)}. Local till {P95(desktopScans)}.
                Product rows read sequentially {examined}.
                Browser scan times ms {string.Join(',',webScans)}
                Local scan times ms {string.Join(',',desktopScans)}
                Local scan allocations {string.Join(',',allocated)}
                Browser through receipt ms {string.Join(',',webTimes)}
                Desktop through sync ms {string.Join(',',desktopTimes)}
                """
            );

        // The store runs on one thread. A repeat scan after a sale-only sync should not rebuild 20,000
        // products and prices. Even just their two UUIDs apiece would be larger than this.
        Assert.InRange(allocated.Skip(1).Max(), 0, 20_000 * 32);
        // Allow catalogue copies and the export, but not a full product scan on every barcode.
        Assert.InRange(examined, 0, 20_000 * Sales / 2);

        async Task WebAsync()
        {
            foreach (var _ in Enumerable.Range(0, Sales))
            {
                var start = watch.ElapsedMilliseconds;
                var id = await web.ScanAsync();
                webScans.Add(watch.ElapsedMilliseconds - start);
                Assert.Contains(id.ToString(), await web.ChargeAsync(id));
                webTimes.Add(watch.ElapsedMilliseconds - start);
            }
        }

        async Task DesktopAsync()
        {
            foreach (var _ in Enumerable.Range(0, Sales))
            {
                var start = watch.ElapsedMilliseconds;
                var before = await till.Till.Store.ReadAsync(_ => GC.GetAllocatedBytesForCurrentThread());
                var basket = await till.Counter.ScanAsync(cashier, WebCounter.Milo);
                desktopScans.Add(watch.ElapsedMilliseconds - start);
                allocated.Add(await till.Till.Store.ReadAsync(_ => GC.GetAllocatedBytesForCurrentThread()) - before);
                Assert.NotNull((await till.Counter.PayAsync(cashier, basket, TestTill.Cash(700_000))).Receipt);
                await till.Till.SyncOnceAsync();
                desktopTimes.Add(watch.ElapsedMilliseconds - start);
            }
        }

        async Task ReconnectAsync()
        {
            var (connection, _) = await box.ListenAsync(register);
            await using var alive = connection;
            foreach (var i in Enumerable.Range(0, Messages))
            {
                await connection.StopAsync();
                await connection.StartAsync();
            }
        }

        async Task BackgroundAsync()
        {
            await exports.RequestAsync(context, Guid.CreateVersion7(), default);
            using var guest = new Browser(box.Address);
            foreach (var i in Enumerable.Range(0, Messages))
            {
                var form = new
                {
                    name = "Test Owner",
                    shopName = "Test Market",
                    email = $"owner{i}@example.test",
                    shopCode = $"store{i}",
                    offer = "box",
                };
                Assert.Contains("signup\\u002Fsent", await guest.PostAsync("/signup", form));
            }
            await Until.TrueAsync(
                async () =>
                    await db.OneAsync("SELECT status FROM export_job") == "inventoried"
                    && mail.Asked.Count(m => m.Path == "/emails") >= Messages,
                () => box.Log,
                40
            );
        }
    }

    private static long P95(List<long> timings) => timings.Order().ElementAt((95 * timings.Count + 99) / 100 - 1);
}
