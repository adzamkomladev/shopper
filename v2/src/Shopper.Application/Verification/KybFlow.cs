using System.Text.Json.Nodes;
using Shopper.Application.Workflows;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Verification;

/// <summary>Each resubmission gets its own checks. A superseded worker can never expire a newer approval.</summary>
public sealed class KybFlow(CommandRunner commands) : CaseFlow(commands, "kyb")
{
    protected override async Task<string?> KeyAsync(CommandScope scope, Guid id, CancellationToken ct)
    {
        var version = await scope.Db.FirstAsync(
            $"SELECT version FROM kyb_case WHERE org_id={scope.OrgId} AND org_id={id}",
            r => (int?)r.GetInt32(0),
            ct
        );
        if (version is null)
            return null;
        var legacy = $"kyb-{id}";
        if (
            await scope.Db.FirstAsync(
                $"""
                SELECT true FROM workflow_run WHERE org_id={id} AND instance_id={legacy} AND status IN ('running','waiting')
                """,
                r => r.GetBoolean(0),
                ct
            )
        )
            throw new RuleException("workflow_exists", "The previous service is still checking this business.");
        return $"{legacy}-{version}";
    }

    protected override async Task<CaseWait> AdvanceAsync(CommandScope scope, Guid id, string key, CancellationToken ct)
    {
        var item = await scope.Db.FirstAsync(
            $"""
            SELECT version,status,expires_on FROM kyb_case WHERE org_id={scope.OrgId}
            """,
            r => (Version: r.GetInt32(0), Status: r.GetString(1), Due: r.Maybe<DateOnly>(2)),
            ct
        );
        if (key != $"kyb-{id}-{item.Version}")
            return await EndAsync(scope, id, key, "superseded", "kyb.close", ct);
        if (item.Status == "submitted")
        {
            var result = await CommandRunner.StepAsync(scope, new Checkpoint(key, Kind, "registry", "waiting"), CheckAsync, ct);
            if (result.Audit is { } audit)
                await scope.AuditAsync("kyb.checks", audit, ct);
            if (!result.Output["ok"]!.GetValue<bool>())
                return await EndAsync(scope, id, key, "checks_failed", "kyb.close", ct);
            return new CaseWait();
        }
        if (item.Status == "in_review")
            return new CaseWait();
        if (item.Status != "approved")
            return await EndAsync(scope, id, key, item.Status, "kyb.close", ct);
        if (item.Due is not { } day)
            return new CaseWait();
        var due = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        if (due > DateTimeOffset.UtcNow)
            return new CaseWait(due);
        await scope.Db.ExecuteAsync($"UPDATE kyb_case SET status='expired',updated_at=now() WHERE org_id={id}", ct);
        await scope.AuditAsync("kyb.expire", About(id, key, "expired"), ct);
        return await EndAsync(scope, id, key, "expired", "kyb.close", ct);

        async Task<Outcome<JsonObject>> CheckAsync(CommandScope current)
        {
            // Validate references without treating a database row as proof of the uploaded bytes.
            var checks = await current.Db.FirstAsync(
                $$"""
                SELECT coalesce(tin ~ '^[PCGQV][0-9]{10}$',false),jsonb_array_length(directors)>0,
                  NOT EXISTS(SELECT FROM jsonb_array_elements(directors) d WHERE coalesce(d->>'ghanaCard','') !~ '^GHA-[0-9]{9}-[0-9]$'),
                  NOT EXISTS(SELECT FROM jsonb_array_elements(directors) d WHERE coalesce(d->>'cardExpiresOn','') <= current_date::text)
                    AND NOT EXISTS(SELECT FROM jsonb_array_elements(documents) d WHERE d->>'expiresOn' <= current_date::text),
                  (SELECT count(DISTINCT d->>'kind') FROM jsonb_array_elements(documents) d
                    WHERE d->>'kind' IN ('registration_certificate','tin_certificate')) = 2 AND NOT EXISTS(
                    SELECT FROM (SELECT d->>'assetId' AS ref FROM jsonb_array_elements(documents) d
                      UNION ALL SELECT d->>'cardAssetId' FROM jsonb_array_elements(directors) d) upload
                    WHERE NOT EXISTS (SELECT FROM asset a WHERE a.org_id={{id}} AND a.id::text=ref AND a.purpose='kyb_document'))
                FROM kyb_case WHERE org_id={{id}}
                """,
                r => new[] { r.GetBoolean(0), r.GetBoolean(1), r.GetBoolean(2), r.GetBoolean(3), r.GetBoolean(4) },
                ct
            );
            string[] names = ["tin", "directors", "ghana_card", "card_expiry", "documents"];
            var results = new JsonArray([.. names.Select((name, i) => new JsonObject { ["check"] = name, ["ok"] = checks![i] })]);
            var ok = checks!.All(check => check);
            await current.Db.ExecuteAsync(
                $"""
                UPDATE kyb_case SET status={(ok ? "submitted" : "checks_failed")}, checks={(JsonNode)results},updated_at=now()
                WHERE org_id={id} AND version={item.Version}
                """,
                ct
            );
            var outcome = new JsonObject { ["ok"] = ok, ["pending"] = new JsonArray("documents", "settlement_bank") };
            return new Outcome<JsonObject>(outcome, new AuditDetails(outcome) { Entity = "kyb_case", EntityId = id });
        }
    }
}
