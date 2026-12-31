using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Domain;
using Shopper.Persistence;

namespace Shopper.Application.Reports;

public sealed record DayComparison(long Journal, long ZTotal, Guid[] Missing)
{
    public long Difference => Money.Subtract(Journal, ZTotal);

    public JsonObject Snapshot() =>
        new()
        {
            ["journal"] = Journal,
            ["zTotal"] = ZTotal,
            ["difference"] = Difference,
            ["missing"] = new JsonArray([.. Missing.Select(id => JsonValue.Create(id.ToString()))]),
        };

    // Compare gross sales, including redemptions, before returns. A Z belongs to the day it closed.
    public static async Task<DayComparison> ReadAsync(
        NpgsqlConnection db,
        Guid org,
        Guid[] branches,
        DateOnly day,
        CancellationToken ct
    )
    {
        var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var end = start.AddDays(1);
        var posted = await new TradingDay(org, branches, day).TotalsAsync(db, ct);
        var z = await db.FirstAsync(
            $"""
            SELECT coalesce(sum((report->'sales'->>'gross')::bigint),0)::bigint FROM shift
            WHERE org_id={org} AND branch_id=ANY({branches}) AND closed_at>={start} AND closed_at<{end}
            """,
            r => r.GetInt64(0),
            ct
        );
        var missing = await db.QueryAsync(
            $"""
            SELECT DISTINCT s.device_id FROM sale s
            WHERE s.org_id={org} AND s.branch_id=ANY({branches}) AND s.occurred_at>={start} AND s.occurred_at<{end}
              AND NOT EXISTS (SELECT FROM shift z WHERE z.org_id=s.org_id AND z.device_id=s.device_id
                AND z.branch_id=s.branch_id AND z.opened_at<=s.occurred_at AND z.closed_at>=s.occurred_at AND z.closed_at<{end})
            ORDER BY s.device_id
            """,
            r => r.GetGuid(0),
            ct
        );
        return new DayComparison(Money.Add(posted.Takings, posted.PaidWithPoints), z, [.. missing]);
    }
}
