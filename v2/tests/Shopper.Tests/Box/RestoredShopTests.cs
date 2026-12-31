using System.Diagnostics;
using System.Net;
using Npgsql;
using Shopper.Desktop.Registers;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>Logical PostgreSQL backup to another disposable database, then recovery of a later sale.</summary>
public sealed class RestoredShopTests
{
    [Fact]
    public async Task A_dump_restores_the_shop_and_the_till_replays_a_later_sale_once()
    {
        RequireLocal(new NpgsqlConnectionStringBuilder(Database.Server));
        await using var source = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(source);
        await using var box = await Box.StartAsync(source);
        await using var till = await TestTill.EnrolAsync(box, source, shop);
        var cashier = await till.ReadyAsync();
        await box.KillAsync();
        var before = await SnapshotAsync(source);
        var file = Path.Combine(Path.GetTempPath(), $"shopper-backup-{Guid.CreateVersion7()}.dump");
        try
        {
            await RunAsync(source, "pg_dump", "-Fc", "--no-owner", "-f", file);
            Assert.True(new FileInfo(file).Length > 0);
            await using var restored = await Database.EmptyAsync();
            await RunAsync(restored, "pg_restore", "--exit-on-error", "--no-owner", file);
            Assert.Equal(before, await SnapshotAsync(restored));
            await box.StartAsync();
            var receipt = (await till.SellAsync(cashier, WebCounter.Milo, 700_000)).Receipt!;
            await till.Till.SyncOnceAsync();
            Assert.Equal("1", await source.OneAsync("SELECT count(*) FROM sale"));
            await box.KillAsync();
            var folder = await till.LeaveAsync();
            await using var replacement = await Box.StartAsync(restored);
            using (var home = RegisterHome.Take(folder)!)
                home.Save(home.Read()! with { Server = replacement.Address });
            var recovered = await TestTill.OpenAsync(folder);
            await recovered.Till.SyncOnceAsync();
            await recovered.Till.SyncOnceAsync();
            Assert.Equal(receipt.Header.ReceiptNumber, await restored.OneAsync("SELECT receipt_number FROM sale"));
            Assert.Equal(
                "1|1|1",
                await restored.OneAsync(
                    "SELECT concat_ws('|',(SELECT count(*) FROM sale),(SELECT count(*) FROM journal_entry WHERE source='sale'),(SELECT count(*) FROM stock_movement WHERE reason='sale'))"
                )
            );
            Assert.Empty(await restored.RowsAsync("SELECT entry_id FROM journal_line GROUP BY entry_id HAVING sum(amount)<>0"));
            Assert.Equal((0, 0), (recovered.Till.Status.Pending, recovered.Till.Status.Blocked));
            await recovered.LeaveAsync();
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static Task<string> SnapshotAsync(Database db) =>
        db.OneAsync(
            "SELECT concat_ws('|',(SELECT count(*) FROM org),(SELECT count(*) FROM product),(SELECT count(*) FROM role_permission),(SELECT count(*) FROM sale),(SELECT count(*) FROM journal_entry),(SELECT count(*) FROM stock_movement),(SELECT count(*) FROM audit_log),(SELECT coalesce(max(chain_seq),0) FROM audit_log),(SELECT coalesce(hash,'') FROM audit_log ORDER BY chain_seq DESC LIMIT 1))"
        );

    private static void RequireLocal(NpgsqlConnectionStringBuilder connection) =>
        Assert.True(
            connection.Host == "localhost"
                || (IPAddress.TryParse(connection.Host, out var address) && IPAddress.IsLoopback(address))
        );

    private static async Task RunAsync(Database database, string program, params string[] arguments)
    {
        var connection = new NpgsqlConnectionStringBuilder(database.ConnectionString);
        Assert.Matches("^t_[0-9a-f]{32}$", database.Name);
        Assert.Equal(database.Name, connection.Database);
        var start = new ProcessStartInfo(program, ["-d", database.Name, .. arguments]) { RedirectStandardError = true };
        start.Environment.Remove("PGHOSTADDR");
        start.Environment.Remove("PGSERVICE");
        start.Environment.Remove("PGSERVICEFILE");
        start.Environment["PGHOST"] = connection.Host;
        start.Environment["PGPORT"] = connection.Port.ToString();
        start.Environment["PGUSER"] = connection.Username;
        start.Environment["PGPASSWORD"] = connection.Password;
        using var process = Process.Start(start)!;
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, error);
    }
}
