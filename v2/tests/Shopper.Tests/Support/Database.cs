using System.Diagnostics;
using System.IO.Compression;
using Npgsql;
using Shopper.Persistence;

namespace Shopper.Tests.Support;

/// <summary>
/// A private copy of v1's database as it stood after the golden day, adopted by v2's migrator. Copies come from one
/// template, so each test may change what it likes.
/// </summary>
public sealed class Database : IAsyncDisposable
{
    private static readonly string Server = Environment.GetEnvironmentVariable("SHOPPER_TEST_POSTGRES")
        ?? "Host=127.0.0.1;Port=55432;Username=postgres;Password=test";

    private static readonly Lazy<Task<string>> Template = new(BuildTemplateAsync);

    public string Name { get; } = $"t_{Guid.NewGuid():N}";
    public string ConnectionString => $"{Server};Database={Name}";
    public NpgsqlDataSource Source { get; private set; } = null!;

    public static async Task<Database> CreateAsync()
    {
        var database = new Database();
        await AdminAsync($"CREATE DATABASE {database.Name} TEMPLATE {await Template.Value}");
        database.Source = NpgsqlDataSource.Create(database.ConnectionString);
        return database;
    }

    /// <summary>The same shop before the golden day's first sale.</summary>
    public static async Task<Database> BeforeTradingAsync()
    {
        var database = await CreateAsync();
        // Sales, journals and audit rows refuse to be deleted; only a test rewinds them.
        await database.RunAsync(
            """
            SET session_replication_role = replica;
            DELETE FROM journal_line; DELETE FROM journal_entry; DELETE FROM stock_movement; DELETE FROM fiscal_doc;
            DELETE FROM sale_tender; DELETE FROM sale_line; DELETE FROM sale; DELETE FROM store_day;
            """
        );
        return database;
    }

    public async Task RunAsync(string sql)
    {
        await using var connection = await Source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
        connection.UnprepareAll();
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>A one-column query's rows as text.</summary>
    public async Task<List<string>> RowsAsync(string sql)
    {
        await using var connection = await Source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
            rows.Add(reader.IsDBNull(0) ? "null" : reader.GetValue(0).ToString()!);
        return rows;
    }

    public async Task<string> OneAsync(string sql) => (await RowsAsync(sql)).Single();

    public async ValueTask DisposeAsync()
    {
        await Source.DisposeAsync();
        await AdminAsync($"DROP DATABASE IF EXISTS {Name} WITH (FORCE)");
    }

    /// <summary>An empty database, for the first start of a new shop.</summary>
    public static async Task<Database> EmptyAsync()
    {
        var database = new Database();
        await AdminAsync($"CREATE DATABASE {database.Name}");
        database.Source = NpgsqlDataSource.Create(database.ConnectionString);
        return database;
    }

    private static async Task<string> BuildTemplateAsync()
    {
        var name = $"golden_{Process.GetCurrentProcess().Id}";
        await AdminAsync($"DROP DATABASE IF EXISTS {name}");
        await AdminAsync($"CREATE DATABASE {name}");
        await using var file = File.OpenRead(Path.Combine(Golden.Folder, "server.sql.gz"));
        using var script = new StreamReader(new GZipStream(file, CompressionMode.Decompress));
        await using var source = NpgsqlDataSource.Create($"{Server};Database={name};Pooling=false");
        await using (var connection = await source.OpenConnectionAsync())
        {
            await using var restore = new NpgsqlCommand(await script.ReadToEndAsync(), connection);
            await restore.ExecuteNonQueryAsync();
        }
        await Migrator.ApplyAsync(source);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => AdminAsync($"DROP DATABASE IF EXISTS {name} WITH (FORCE)").Wait();
        return name;
    }

    private static async Task AdminAsync(string sql)
    {
        await using var connection = new NpgsqlConnection($"{Server};Database=postgres;Pooling=false");
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
