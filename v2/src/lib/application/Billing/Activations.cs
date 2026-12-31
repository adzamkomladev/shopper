using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Billing;

public sealed class Activations(CommandRunner commands, NpgsqlDataSource source, LicenceIssuer issuer)
{
    public Task IssueAsync(CommandContext context, string? code, CancellationToken ct)
    {
        var box = LicenceIssuer.Decode(code);
        return commands.RunAsync(
            "billing.licence.issued",
            context,
            async scope =>
            {
                await LicenceSales.AuthorizeAsync(scope, ct);
                var row = await scope.Db.FirstAsync(
                    $"""
                    SELECT p.id,o.name,p.terminals,((p.paid_at AT TIME ZONE 'UTC')+make_interval(months=>p.maintenance_months))::date::text,
                           p.machine,p.licence->>'key'
                    FROM licence_purchase p JOIN org o ON o.id=p.org_id
                    WHERE p.org_id={scope.OrgId} AND p.kind='licence' AND p.status='paid'
                    """,
                    r =>
                        (
                            Id: r.GetGuid(0),
                            Name: r.GetString(1),
                            Terminals: r.GetInt32(2),
                            Until: r.GetString(3),
                            Machine: r.Text(4),
                            Key: r.Text(5)
                        ),
                    ct
                );
                if (row.Id == Guid.Empty)
                    throw new RuleException("NOT_PAID", "Pay for the licence before activating it.");
                if (row.Machine is not null)
                    return row.Machine == box.Machine && row.Key == box.Key
                        ? new Outcome<bool>(false, null)
                        : throw new RuleException("BOUND", "This licence already belongs to another box.");
                var id = Guid.CreateVersion7();
                var licence = issuer.Issue(scope.OrgId, id, row.Name, box, row.Terminals, row.Until, DateTimeOffset.UtcNow);
                await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE licence_purchase SET licence={licence},licence_id={id},machine={box.Machine},updated_at=now()
                    WHERE org_id={scope.OrgId} AND id={row.Id}
                    """,
                    ct
                );
                var key = $"renewal-{id}-{row.Until}";
                await scope.ClaimAsync(key, "renewal", ct);
                scope.Stage(new CaseMoved(scope.OrgId, "renewal", id, key, false));
                return new Outcome<bool>(true, new AuditDetails(new JsonObject { ["licenceId"] = id.ToString() }));
            },
            ct
        );
    }

    public async Task<string?> DownloadAsync(Guid org, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.FirstAsync(
            $"""
            SELECT licence::text FROM licence_purchase p WHERE org_id={org} AND kind='licence' AND status='paid'
              AND NOT EXISTS(SELECT 1 FROM licence_revocation r WHERE r.org_id=p.org_id AND r.licence_id=p.licence_id)
            """,
            r => r.Text(0),
            ct
        );
    }
}
