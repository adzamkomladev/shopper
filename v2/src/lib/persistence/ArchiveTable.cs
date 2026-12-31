using Npgsql;

namespace Shopper.Persistence;

/// <summary>Table names come only from the server's own schema. Sql quotes even those as identifiers.</summary>
public sealed class ArchiveTable
{
    private ArchiveTable(string name) => Name = name;

    public string Name { get; }

    public static Task<List<ArchiveTable>> ListAsync(NpgsqlConnection db, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT c.table_name FROM information_schema.columns c
            JOIN information_schema.tables t USING(table_schema,table_name)
            WHERE c.table_schema='public' AND c.column_name='org_id' AND t.table_type='BASE TABLE'
            ORDER BY c.table_name COLLATE "C"
            """,
            r => new ArchiveTable(r.GetString(0)),
            ct
        );
}
