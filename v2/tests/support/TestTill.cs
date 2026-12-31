using Microsoft.Data.Sqlite;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Desktop;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain.Sales;
using Shopper.Persistence.Commands;

namespace Shopper.Tests.Support;

/// <summary>A native till in its own folder, driven the way its screens drive it.</summary>
public sealed class TestTill : IAsyncDisposable
{
    private RegisterHome _home;

    private TestTill(RegisterHome home, Till till) => (_home, Till) = (home, till);

    public Till Till { get; private set; }
    public Counter Counter => Till.Counter;
    public string Folder => _home.Folder;

    public static string NewFolder() => Directory.CreateTempSubdirectory("shopper-till-").FullName;

    /// <summary>Set up with a manager's code, against a real box.</summary>
    public static async Task<TestTill> EnrolAsync(
        Box box,
        Database database,
        Shop shop,
        string name = "Till 2",
        Uri? address = null
    )
    {
        var home = RegisterHome.Take(NewFolder())!;
        var register = await Enrolment.JoinAsync(home, address ?? box.Address, await CodeAsync(database, shop), name);
        return new TestTill(home, await Till.OpenAsync(home, register));
    }

    public static async Task<string> CodeAsync(Database database, Shop shop)
    {
        var orgId = Guid.Parse(await database.OneAsync("SELECT id FROM org"));
        var branchId = Guid.Parse(await database.OneAsync("SELECT id FROM branch"));
        return (await new Enrollment(shop.Commands).IssueAsync(new CommandContext(orgId, "test"), branchId, default)).Code;
    }

    public static async Task<TestTill> OpenAsync(string folder)
    {
        var home = RegisterHome.Take(folder)!;
        return new TestTill(home, await Till.OpenAsync(home, home.Read()!));
    }

    /// <summary>Closes Shopper and starts it again.</summary>
    /// <param name="now">What the computer's clock says from then on, when it is not the real time.</param>
    public async Task RestartAsync(Func<DateTimeOffset>? now = null)
    {
        await Till.DisposeAsync();
        _home.Dispose();
        _home = RegisterHome.Take(_home.Folder)!;
        Till = await Till.OpenAsync(_home, _home.Read()!, now);
    }

    private bool _left;

    /// <summary>Closes Shopper and leaves its folder, for a window to open.</summary>
    public async Task<string> LeaveAsync()
    {
        if (!_left)
            await Till.DisposeAsync();
        _left = true;
        _home.Dispose();
        return Folder;
    }

    public async Task<Cashier> SignInAsync(string name, string pin)
    {
        var staff = await Till.SignIn.StaffAsync();
        return await Till.SignIn.SignInAsync(staff.Single(s => s.Name == name), pin);
    }

    /// <summary>Signed in, catalogue read, shift open: ready for the first customer.</summary>
    public async Task<Cashier> ReadyAsync(string name = "Efua Mensah", string pin = "1234")
    {
        await Till.SyncOnceAsync();
        var cashier = await SignInAsync(name, pin);
        await Till.Shifts.OpenAsync(cashier, 200 * 10_000);
        return cashier;
    }

    public async Task<PaymentTaken> SellAsync(Cashier cashier, string code, long cash)
    {
        var basket = await Counter.ScanAsync(cashier, code);
        return await Counter.PayAsync(cashier, basket, Cash(cash));
    }

    public static SaleTender Cash(long amount) => new(Guid.CreateVersion7(), TenderKinds.Cash, amount);

    public Task<List<string>> RowsAsync(string sql) => Till.Store.ReadAsync(db => Rows(db, sql));

    public async Task<string> OneAsync(string sql) => (await RowsAsync(sql)).Single();

    public static List<string> Rows(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
            rows.Add(
                string.Join(
                    '|',
                    Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "" : reader.GetString(i))
                )
            );
        return rows;
    }

    public async ValueTask DisposeAsync()
    {
        await LeaveAsync();
        Directory.Delete(Folder, recursive: true);
    }
}
