using System.Collections.Concurrent;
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
    internal static readonly string Server = Environment.GetEnvironmentVariable("SHOPPER_TEST_POSTGRES")
        ?? "Host=127.0.0.1;Port=55432;Username=postgres;Password=test";

    private static readonly ConcurrentDictionary<string, Lazy<Task<string>>> Templates = new();

    public string Name { get; } = $"t_{Guid.NewGuid():N}";
    public string ConnectionString => $"{Server};Database={Name}";
    public NpgsqlDataSource Source { get; private set; } = null!;

    /// <param name="dump">Which recording of v1 to start from; the golden day when not given.</param>
    public static async Task<Database> CreateAsync(string dump = "server.sql.gz")
    {
        var database = new Database();
        var template = await Templates.GetOrAdd(dump, d => new Lazy<Task<string>>(() => BuildTemplateAsync(d))).Value;
        await AdminAsync($"CREATE DATABASE {database.Name} TEMPLATE {template}");
        database.Source = NpgsqlDataSource.Create(database.ConnectionString);
        return database;
    }

    /// <summary>Copies an idle database for a second box in a relocation test.</summary>
    public async Task<Database> CloneAsync()
    {
        await Source.DisposeAsync();
        var copy = new Database();
        await AdminAsync($"CREATE DATABASE {copy.Name} TEMPLATE {Name}");
        Source = NpgsqlDataSource.Create(ConnectionString);
        copy.Source = NpgsqlDataSource.Create(copy.ConnectionString);
        return copy;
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

    /// <summary>Takes a permission from every role, so a test can see the refusal.</summary>
    public Task RevokeAsync(string permission) =>
        RunAsync($"DELETE FROM role_permission WHERE permission_id = (SELECT id FROM permission WHERE code = '{permission}')");

    public Task GrantAsync(string permission) =>
        RunAsync(
            $"""
            INSERT INTO role_permission (org_id, role_id, permission_id)
            SELECT r.org_id, r.id, p.id FROM role r, permission p WHERE p.code = '{permission}'
            ON CONFLICT DO NOTHING
            """
        );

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

    /// <summary>Everything as it is now, to be put back with <see cref="RestoreAsync"/>. Nothing else may be using it.</summary>
    public Task BackUpAsync() => CopyAsync(Name, $"{Name}_backup");

    public async Task RestoreAsync()
    {
        await AdminAsync($"DROP DATABASE {Name} WITH (FORCE)");
        await CopyAsync($"{Name}_backup", Name);
        await AdminAsync($"DROP DATABASE {Name}_backup");
    }

    private async Task CopyAsync(string from, string to)
    {
        Source.Clear();
        await AdminAsync($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{from}'");
        await AdminAsync($"CREATE DATABASE {to} TEMPLATE {from}");
    }

    /// <summary>An empty database, for the first start of a new shop.</summary>
    public static async Task<Database> EmptyAsync()
    {
        var database = new Database();
        await AdminAsync($"CREATE DATABASE {database.Name}");
        database.Source = NpgsqlDataSource.Create(database.ConnectionString);
        return database;
    }

    private static async Task<string> BuildTemplateAsync(string dump)
    {
        var name = $"golden_{dump[..dump.IndexOf('.')]}_{Environment.ProcessId}";
        await AdminAsync($"DROP DATABASE IF EXISTS {name}");
        await AdminAsync($"CREATE DATABASE {name}");
        await using var file = File.OpenRead(Path.Combine(Golden.Folder, dump));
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
