using System.Text.Json.Nodes;
using Shopper.Application.Billing;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Platform;

public sealed record RelayForm(Guid Licence, string? Action, string? Request = null);

/// <summary>Support acts on a specific issued licence. An old tab cannot assign the replacement box.</summary>
public sealed class Relays(ConsoleAccess access, LicenceIssuer issuer)
{
    public Task ChangeAsync(CommandContext staff, string slug, RelayForm form, CancellationToken ct)
    {
        if (form.Action is not ("enrol" or "pause" or "resume" or "revoke" or "move"))
            throw new RuleException("INVALID_ACTION", "Choose a box action.");
        return access.ChangeAsync(
            staff,
            slug,
            ConsoleAccess.Update,
            $"relay.{form.Action}",
            $"platform.relay.{form.Action}",
            async scope =>
            {
                var id = form.Licence;
                var org = scope.OrgId;
                var audit = new JsonObject { ["licenceId"] = id.ToString() };
                if (form.Action == "move")
                {
                    audit["replacement"] = (await MoveAsync(scope, id, form.Request, ct)).ToString();
                    return audit;
                }
                var enable = form.Action == "resume";
                var revoke = form.Action == "revoke";
                var changed =
                    form.Action == "enrol"
                        ? await scope.Db.ExecuteAsync(
                            $"""
                            INSERT INTO relay_box (org_id,licence_id,machine,site,maintenance_until)
                            SELECT org_id,licence_id,machine,licence->>'site',(licence->>'maintenanceUntil')::date
                            FROM licence_purchase p WHERE org_id={org} AND licence_id={id} AND kind='licence' AND status='paid'
                              AND licence IS NOT NULL AND NOT EXISTS(SELECT FROM licence_revocation WHERE licence_id={id})
                            ON CONFLICT DO NOTHING
                            """,
                            ct
                        )
                        : await scope.Db.ExecuteAsync(
                            $"""
                            UPDATE relay_box SET online_orders={enable}, revoked_at=CASE WHEN {revoke} THEN now() END,updated_at=now()
                            WHERE org_id={org} AND licence_id={id} AND revoked_at IS NULL
                              AND (NOT {enable} OR maintenance_until IS NULL OR maintenance_until>=current_date)
                            """,
                            ct
                        );
                if (changed == 0)
                    throw new RuleException("NOT_ACTIVE", "Check the licence, the box’s enrolment and its support date.");
                if (enable)
                    await scope.Db.ExecuteAsync(
                        $"""
                        INSERT INTO subscription (org_id,billing_day,next_invoice_on)
                        VALUES ({org},least(28,extract(day FROM current_date)::integer),(current_date + interval '1 month')::date)
                        ON CONFLICT (org_id) DO NOTHING
                        """,
                        ct
                    );
                if (enable)
                    await BillingSchedule.StartAsync(scope, ct);
                return audit;
            },
            ct
        );
    }

    private async Task<Guid> MoveAsync(CommandScope scope, Guid licence, string? request, CancellationToken ct)
    {
        var org = scope.OrgId;
        var box = LicenceIssuer.Decode(request);
        var record = await scope.Db.FirstAsync(
            $"""
            SELECT machine,licence->>'site',terminals,licence->>'maintenanceUntil'
            FROM licence_purchase WHERE org_id={org} AND licence_id={licence} AND status='paid' AND kind='licence'
            """,
            r => new
            {
                Machine = r.GetString(0),
                Site = r.GetString(1),
                Terminals = r.GetInt32(2),
                Until = r.GetString(3),
            },
            ct
        );
        if (record is null || record.Machine == box.Machine)
            throw new RuleException("INVALID_BOX", "Paste the request code from the replacement box.");
        var replacement = Guid.CreateVersion7();
        var signed = issuer.Issue(org, replacement, record.Site, box, record.Terminals, record.Until, DateTimeOffset.UtcNow);
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO licence_revocation (org_id,licence_id,replaced_by,reason,revoked_at) VALUES ({org},{licence},{replacement},'moved',now())
            """,
            ct
        );
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE relay_box SET revoked_at=coalesce(revoked_at,now()),online_orders=false WHERE org_id={org} AND licence_id={licence}
            """,
            ct
        );
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE licence_purchase SET licence={signed},licence_id={replacement},machine={box.Machine}
            WHERE org_id={org} AND licence_id={licence}
            """,
            ct
        );
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE licence_purchase SET renews_licence_id={replacement} WHERE org_id={org} AND renews_licence_id={licence} AND status='open'
            """,
            ct
        );
        var key = $"renewal-{replacement}-{record.Until}";
        await scope.ClaimAsync(key, "renewal", ct);
        scope.Stage(new CaseMoved(org, "renewal", replacement, key, false));
        return replacement;
    }
}
