using Npgsql;
using Shopper.Persistence;

namespace Shopper.Application.Orders;

public sealed record OrderSlot(DateTimeOffset Start, DateTimeOffset End, bool Open);

/// <param name="Paused">A relay shop's box, which fills the orders, has gone silent in opening hours.</param>
public sealed record SlotChoices(bool Pickup, bool Delivery, bool Paused, IReadOnlyList<OrderSlot> Slots);

/// <summary>When and how a branch hands orders over. A branch nobody has set up takes none.</summary>
public static class StorefrontSlots
{
    /// <summary>How many days ahead a shopper may book, today included.</summary>
    private const int Days = 3;

    /// <summary>Accra keeps UTC all year, so the branch's clock is the UTC clock.</summary>
    public static async Task<SlotChoices> ReadAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid branch,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var hours = await db.FirstAsync(
            $"""
            SELECT f.pickup, f.delivery, f.opens, f.closes, f.slot_minutes, f.slot_capacity, f.lead_minutes,
              EXISTS (SELECT 1 FROM org o WHERE o.id = f.org_id AND o.mode = 'relay'
                  AND EXISTS (SELECT 1 FROM relay_box b WHERE b.org_id = o.id)
                  AND NOT EXISTS (SELECT 1 FROM relay_box b WHERE b.org_id = o.id AND b.last_seen_at > {now.AddMinutes(-5)}))
            FROM branch_fulfilment f WHERE f.org_id = {orgId} AND f.branch_id = {branch}
            """,
            r => new Hours(
                r.GetBoolean(0),
                r.GetBoolean(1),
                r.GetFieldValue<TimeOnly>(2),
                r.GetFieldValue<TimeOnly>(3),
                r.GetInt32(4),
                r.GetInt32(5),
                r.GetInt32(6),
                r.GetBoolean(7)
            ),
            ct
        );
        if (hours is null)
            return new SlotChoices(false, false, false, []);
        // An order whose time to pay ran out gives its place back even before its workflow says so.
        var taken = (
            await db.QueryAsync(
                $"""
                SELECT slot_start, count(*)::int FROM online_order
                WHERE org_id = {orgId} AND branch_id = {branch} AND slot_start >= {now}
                  AND (status IN ('paid', 'accepted') OR (status = 'placed' AND hold_expires_at > {now})) GROUP BY slot_start
                """,
                r => (Start: r.Time(0), Orders: r.GetInt32(1)),
                ct
            )
        ).ToDictionary(r => r.Start, r => r.Orders);
        var clock = TimeOnly.FromDateTime(now.UtcDateTime);
        return new SlotChoices(
            hours.Pickup,
            hours.Delivery,
            hours.Silent && clock >= hours.Opens && clock < hours.Closes,
            [
                .. Starts(hours, now)
                    .Select(start => new OrderSlot(
                        start,
                        start.AddMinutes(hours.Minutes),
                        taken.GetValueOrDefault(start) < hours.Capacity
                    )),
            ]
        );
    }

    private static IEnumerable<DateTimeOffset> Starts(Hours hours, DateTimeOffset now)
    {
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        for (var day = 0; day < Days; day++)
        {
            var closes = today.AddDays(day) + hours.Closes.ToTimeSpan();
            for (
                var start = today.AddDays(day) + hours.Opens.ToTimeSpan();
                start.AddMinutes(hours.Minutes) <= closes;
                start = start.AddMinutes(hours.Minutes)
            )
                if (start >= now.AddMinutes(hours.Lead))
                    yield return start;
        }
    }

    private sealed record Hours(
        bool Pickup,
        bool Delivery,
        TimeOnly Opens,
        TimeOnly Closes,
        int Minutes,
        int Capacity,
        int Lead,
        bool Silent
    );
}
