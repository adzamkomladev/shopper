using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

/// <summary>Settles two edits of one customer, field by field, from the audit log's own history.</summary>
internal static class CustomerEdits
{
    /// <summary>
    /// The till's changes that nobody has written over since. An edit from a till counts from when the cashier made it, not
    /// from when it was uploaded.
    /// </summary>
    public static async Task<Dictionary<string, string?>> StillNewestAsync(
        CommandScope scope,
        CustomerChange change,
        int currentVersion,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        if (change.BaseVersion == currentVersion)
            return change.Changes!;
        // A till's edit counts for every field it wrote, also with the value that was there. An edit from before v2 names no
        // fields, and its masked values stand in for them.
        var later = await scope.Db.QueryAsync(
            $"""
            SELECT before::text, after::text, coalesce(payload->'applied', payload->'changed')::text, coalesce((payload->>'occurredAt')::timestamptz, created_at) FROM audit_log
            WHERE org_id = {scope.OrgId} AND entity = 'customer' AND entity_id = {change.Id}
              AND command IN ('customer.update', 'customer.till.update') AND (payload->>'version')::int > {change.BaseVersion}
            """,
            r =>
                (
                    Before: JsonNode.Parse(r.GetString(0))!,
                    After: JsonNode.Parse(r.GetString(1))!,
                    Changed: r.Text(2) is { } names ? JsonNode.Parse(names)!.AsArray() : null,
                    At: r.Time(3)
                ),
            ct
        );
        bool WrittenOver(string field) =>
            later.Any(edit =>
                edit.At > at
                && (
                    edit.Changed?.Any(name => name!.GetValue<string>() == field)
                    ?? !JsonNode.DeepEquals(edit.Before[field], edit.After[field])
                )
            );
        return change.Changes!.Where(c => !WrittenOver(c.Key)).ToDictionary();
    }
}
