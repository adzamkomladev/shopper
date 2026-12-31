using Npgsql;
using Runwick.Postgres.Migrations;
using Shopper.Persistence;

namespace Shopper.Apps.Aster.Setup;

internal static class DatabaseStart
{
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    /// <summary>Waits for PostgreSQL, which often starts beside this process, then brings both schemas up to date.</summary>
    public static async Task PrepareAsync(string connectionString, CancellationToken ct)
    {
        await using var source = NpgsqlDataSource.Create(connectionString);
        for (var until = DateTimeOffset.UtcNow + Patience; ; await Task.Delay(500, ct))
            try
            {
                await using var _ = await source.OpenConnectionAsync(ct);
                break;
            }
            catch (NpgsqlException starting) when (starting.IsTransient && DateTimeOffset.UtcNow < until) { }
        await Migrator.ApplyAsync(source, ct);
        await RunwickPostgresMigrations.MigrateAsync(connectionString);
    }
}
