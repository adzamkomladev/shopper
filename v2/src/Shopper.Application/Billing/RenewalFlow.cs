using System.Globalization;
using System.Text.Json.Nodes;
using Shopper.Application.Workflows;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Billing;

/// <summary>Record each renewal date once. A due reminder is not proof of purchase.</summary>
public sealed class RenewalFlow(CommandRunner commands) : CaseFlow(commands, "renewal")
{
    protected override Task<string?> KeyAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"""
            SELECT licence->>'maintenanceUntil' FROM licence_purchase WHERE org_id={scope.OrgId} AND licence_id={id}
              AND status='paid' AND licence->>'maintenanceUntil' IS NOT NULL
            """,
            r => $"renewal-{id}-{r.GetString(0)}",
            ct
        );

    /// <summary>Woken by the renewal purchase. Settling it moves the licence date, so the key comes from the term it renews.</summary>
    protected override Task<(Guid Id, string? Key)> WakeTargetAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"""
            SELECT renews_licence_id,renews_until FROM licence_purchase
            WHERE org_id={scope.OrgId} AND id={id} AND kind='renewal'
            """,
            r => (r.GetGuid(0), (string?)$"renewal-{r.GetGuid(0)}-{r.GetFieldValue<DateOnly>(1):yyyy-MM-dd}"),
            ct
        );

    protected override async Task<CaseWait> AdvanceAsync(CommandScope scope, Guid id, string key, CancellationToken ct)
    {
        var day = DateOnly.ParseExact(key[^10..], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (
            await scope.Db.FirstAsync(
                $"""
                SELECT true FROM licence_purchase WHERE org_id={scope.OrgId} AND renews_licence_id={id} AND renews_until={day} AND status='paid'
                """,
                r => r.GetBoolean(0),
                ct
            )
        )
            return await EndAsync(scope, id, key, "paid", "billing.renewal.record", ct);
        var expiry = await scope.Db.FirstAsync(
            $"""
            SELECT (licence->>'maintenanceUntil')::date FROM licence_purchase
            WHERE org_id={scope.OrgId} AND licence_id={id} AND status='paid'
            """,
            r => r.Maybe<DateOnly>(0),
            ct
        );
        if (expiry != day)
            return await EndAsync(scope, id, key, "closed", "billing.renewal.record", ct);
        foreach (var days in new[] { 30, 7, 0 })
        {
            var due = new DateTimeOffset(day.AddDays(-days).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            if (due > DateTimeOffset.UtcNow)
                return new CaseWait(due);
            var result = await CommandRunner.StepAsync(
                scope,
                new Checkpoint(key, Kind, $"remind-{days}", "waiting"),
                _ =>
                {
                    var output = new JsonObject
                    {
                        ["licenceId"] = id.ToString(),
                        ["days"] = days,
                        ["maintenanceUntil"] = day.ToString("yyyy-MM-dd"),
                    };
                    return Task.FromResult(new Outcome<JsonObject>(output, new AuditDetails(output)));
                },
                ct
            );
            if (result.Audit is { } audit)
                await scope.AuditAsync("billing.renewal.due", audit, ct);
        }
        return await EndAsync(scope, id, key, "closed", "billing.renewal.record", ct);
    }
}
