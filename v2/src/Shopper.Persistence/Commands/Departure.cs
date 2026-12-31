using Npgsql;
using Shopper.Domain;

namespace Shopper.Persistence.Commands;

/// <summary>The legacy transfer owns the shop from sealing through a verified handover, including a lost commit reply.</summary>
public sealed record Departure(string? Message)
{
    public static Task<Departure?> ReadAsync(
        NpgsqlConnection db,
        Guid org,
        Guid? device,
        CancellationToken ct,
        bool claiming = false
    ) =>
        db.FirstAsync(
            $"""
            SELECT CASE WHEN status='moved' THEN relocations->{device.ToString()}->>'message' END
            FROM cloud_move WHERE org_id={org} AND status<>'failed'
            UNION ALL
            SELECT CASE WHEN status='archived' THEN relocations->{device.ToString()}->>'message' END
            FROM box_move WHERE org_id={org} AND status IN ('open','claimed','archived')
            UNION ALL
            SELECT NULL::text FROM archive_import WHERE org_id={org} AND status='importing' AND NOT {claiming}
            LIMIT 1
            """,
            r => new Departure(r.Text(0)),
            ct
        );

    public static async Task RequireAuthorityAsync(NpgsqlConnection db, Guid org, CancellationToken ct, bool claiming = false)
    {
        // A relocation claim itself locks the import and requires ready. Preserve its existing 409 response while importing.
        if (await ReadAsync(db, org, null, ct, claiming) is not null)
            throw new RuleException(
                "MOVING",
                "This shop is moving. Keep pending work on this till until the new server is ready."
            );
    }
}
