using Npgsql;
using Shopper.Persistence;

namespace Shopper.Application.Registers;

public sealed record RegisterRow(
    Guid Id,
    string Name,
    string Code,
    string Branch,
    bool Browser,
    DateTimeOffset AddedAt,
    DateTimeOffset? LastSale
);

public static class RegisterList
{
    public static Task<List<RegisterRow>> ReadAsync(NpgsqlConnection db, Guid orgId, Guid[] branches, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT d.id, d.name, b.code || '-' || d.code, b.name, d.surface = 'browser', d.created_at,
              (SELECT max(s.occurred_at) FROM sale s WHERE s.org_id = d.org_id AND s.device_id = d.id)
            FROM device d JOIN branch b ON b.org_id = d.org_id AND b.id = d.branch_id
            WHERE d.org_id = {orgId} AND (cardinality({branches}) = 0 OR b.id = ANY({branches})) ORDER BY b.name, d.code
            """,
            r => new RegisterRow(
                r.GetGuid(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetBoolean(4),
                r.Time(5),
                r.IsDBNull(6) ? null : r.Time(6)
            ),
            ct
        );
}
