using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Shopper.Persistence;

/// <summary>
/// Applies the embedded SQL steps in order, once each, under a lock. A database v1 already migrated to its last step is
/// adopted as the baseline, so a shop upgrades in place with its data.
/// </summary>
public static class Migrator
{
    private const string Baseline = "0000_baseline";

    /// <summary>v1's migration journal length at the schema the baseline was taken from (0061 is the 62nd).</summary>
    private const long LastV1Migrations = 62;

    public static async Task ApplyAsync(NpgsqlDataSource source, CancellationToken ct = default)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync($"SELECT pg_advisory_xact_lock(hashtextextended('shopper.migrate', 0))", ct);
        await connection.ExecuteAsync(
            $"CREATE TABLE IF NOT EXISTS schema_migration (name text PRIMARY KEY, sha256 text NOT NULL, applied_at timestamptz NOT NULL DEFAULT now())",
            ct
        );
        var applied = (
            await connection.QueryAsync(
                $"SELECT name, sha256 FROM schema_migration",
                r => (Name: r.GetString(0), Hash: r.GetString(1)),
                ct
            )
        ).ToDictionary(r => r.Name, r => r.Hash);
        foreach (var name in Names())
        {
            var script = await ReadAsync(name, ct);
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(script)));
            if (applied.TryGetValue(name, out var known))
            {
                if (known != hash)
                    throw new InvalidOperationException(
                        $"Migration {name} changed after it was applied. Add a new step instead."
                    );
                continue;
            }
            if (name != Baseline || !await IsCurrentV1Async(connection, ct))
                await RunAsync(connection, script, ct);
            await connection.ExecuteAsync($"INSERT INTO schema_migration (name, sha256) VALUES ({name}, {hash})", ct);
        }
        await transaction.CommitAsync(ct);
    }

    private static IEnumerable<string> Names() =>
        Assembly.GetExecutingAssembly().GetManifestResourceNames().Order(StringComparer.Ordinal);

    private static async Task<string> ReadAsync(string name, CancellationToken ct)
    {
        await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(ct);
    }

    private static async Task RunAsync(NpgsqlConnection connection, string script, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(script, connection) { CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync(ct);
        // The baseline is a pg_dump, which empties the search path for its own transaction.
        await connection.ExecuteAsync($"SELECT set_config('search_path', 'public', true)", ct);
    }

    private static async Task<bool> IsCurrentV1Async(NpgsqlConnection connection, CancellationToken ct)
    {
        if (
            await connection.FirstAsync(
                $"SELECT to_regclass('drizzle.__drizzle_migrations') IS NOT NULL",
                r => r.GetBoolean(0),
                ct
            )
            is false
        )
            return false;
        var count = await connection.FirstAsync($"SELECT count(*) FROM drizzle.__drizzle_migrations", r => r.GetInt64(0), ct);
        return count == LastV1Migrations
            ? true
            : throw new InvalidOperationException(
                $"This database has {count} of v1's {LastV1Migrations} migrations. Update it to the last v1 release first."
            );
    }
}
