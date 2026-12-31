using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> LocationsAsync(CancellationToken ct)
    {
        DeskOption[] choices = [new("yes", "Yes"), new("no", "No")];
        var stores = Wide("branch.write")
            ? await Db.QueryAsync(
                $"SELECT id,name FROM store WHERE org_id={Org} ORDER BY name,id",
                r => new DeskOption(r.GetGuid(0).ToString(), r.GetString(1)),
                ct
            )
            : [];
        var rows = await Db.QueryAsync(
            $"""
            SELECT b.id,b.name,s.name,b.alert_phones,coalesce(f.pickup,false),coalesce(f.delivery,false),
              coalesce(f.delivery_fee,0),coalesce(to_char(f.opens,'HH24:MI'),'08:00'),coalesce(to_char(f.closes,'HH24:MI'),'20:00'),
              coalesce(f.slot_minutes,60),coalesce(f.slot_capacity,10),coalesce(f.lead_minutes,60),concat(b.xmin::text,'/',f.xmin::text),b.store_id,
              NOT EXISTS(SELECT FROM device WHERE org_id=b.org_id AND branch_id=b.id)
              AND NOT EXISTS(SELECT FROM device_enrollment WHERE org_id=b.org_id AND branch_id=b.id)
              AND NOT EXISTS(SELECT FROM stock_document WHERE org_id=b.org_id AND branch_id=b.id)
              AND NOT EXISTS(SELECT FROM stock_take WHERE org_id=b.org_id AND branch_id=b.id)
              AND NOT EXISTS(SELECT FROM online_order WHERE org_id=b.org_id AND branch_id=b.id)
              AND NOT EXISTS(SELECT FROM price WHERE org_id=b.org_id AND branch_id=b.id)
              AND NOT EXISTS(SELECT FROM member_branch WHERE org_id=b.org_id AND branch_id=b.id)
              AND f.branch_id IS NULL,
              EXISTS(SELECT FROM branch other WHERE other.org_id=b.org_id AND other.id<>b.id)
            FROM branch b JOIN store s ON s.org_id=b.org_id AND s.id=b.store_id
            LEFT JOIN branch_fulfilment f ON f.org_id=b.org_id AND f.branch_id=b.id
            WHERE b.org_id={Org} AND (cardinality({Branches})=0 OR b.id=ANY({Branches}))
              AND ({Target}::text IS NULL OR b.id::text={Target}) AND (b.name ILIKE {Pattern} OR s.name ILIKE {Pattern})
            ORDER BY b.name,b.id LIMIT {Limit} OFFSET {Offset}
            """,
            r =>
            {
                var pickup = r.GetBoolean(4);
                var delivery = r.GetBoolean(5);
                var mode = (pickup, delivery) switch
                {
                    (true, true) => "Pickup and delivery",
                    (true, false) => "Pickup only",
                    (false, true) => "Delivery only",
                    _ => "Online orders off",
                };
                DeskAction[] actions = May("branch.write")
                    ?
                    [
                        new(
                            "edit",
                            "Edit branch",
                            [
                                new("name", "Branch name", r.GetString(1)),
                                new("phones", "Alert phones", string.Join(", ", r.GetFieldValue<string[]>(3)), Required: false),
                            ]
                        ),
                        new(
                            "fulfilment",
                            "Online orders",
                            [
                                Choice("pickup", "Pickup", choices, pickup ? "yes" : "no"),
                                Choice("delivery", "Delivery", choices, delivery ? "yes" : "no"),
                                new("fee", "Delivery fee", Money.ToInput(r.GetInt64(6)), "money"),
                                new("opens", "Opens", r.GetString(7), "time"),
                                new("closes", "Closes", r.GetString(8), "time"),
                                Choice(
                                    "minutes",
                                    "Slot length",
                                    [new("30", "30 minutes"), new("60", "1 hour"), new("120", "2 hours")],
                                    r.GetInt32(9).ToString()
                                ),
                                new("capacity", "Capacity per slot", r.GetInt32(10).ToString()),
                                new("lead", "Lead time in minutes", r.GetInt32(11).ToString()),
                            ]
                        ),
                    ]
                    : [];
                if (stores.Count > 0 && r.GetBoolean(14))
                {
                    var others = stores.Where(s => s.Value != r.GetGuid(13).ToString()).ToArray();
                    if (others.Length > 0)
                        actions =
                        [
                            .. actions,
                            new("move", "Move to another store", [Choice("store", "Destination store", others)], true),
                        ];
                    if (r.GetBoolean(15))
                        actions = [.. actions, new("remove", "Remove unused branch", [], true)];
                }
                return new DeskRow(
                    r.GetGuid(0).ToString(),
                    r.GetString(1),
                    $"{r.GetString(2)} · {mode}",
                    pickup || delivery ? $"{r.GetString(7)} – {r.GetString(8)}" : "",
                    r.GetString(12),
                    actions
                );
            },
            ct
        );
        return new(
            "Use up to three different Ghana alert phone numbers, separated by commas. Online order slots use Accra time.",
            [],
            rows
        );
    }

    private async Task LocationAsync(DeskEdit edit, CancellationToken ct)
    {
        var id = Guid.Parse(edit.Id);
        var v = edit.Values;
        if (edit.Action == "move")
        {
            await Db.ExecuteAsync(
                $"UPDATE branch SET store_id={Guid.Parse(v["store"])},updated_at=now() WHERE org_id={Org} AND id={id}",
                ct
            );
            return;
        }
        if (edit.Action == "remove")
        {
            try
            {
                await Db.ExecuteAsync($"DELETE FROM branch WHERE org_id={Org} AND id={id}", ct);
            }
            catch (Npgsql.PostgresException used) when (used.SqlState == Npgsql.PostgresErrorCodes.ForeignKeyViolation)
            {
                throw new RuleException("CONFLICT", "This branch has linked records and must be kept.");
            }
            return;
        }
        if (edit.Action == "edit")
        {
            var phones =
                v["phones"] == ""
                    ? []
                    : v["phones"]
                        .Split(',')
                        .Select(phone =>
                            CustomerFields.NormalPhone(phone)
                            ?? throw new RuleException("MALFORMED", "Enter a valid Ghana alert phone number.")
                        )
                        .ToArray();
            if (phones.Length > 3 || phones.Distinct().Count() != phones.Length)
                throw new RuleException("MALFORMED", "Use up to three distinct alert phone numbers.");
            if (v["name"].Length > 120)
                throw new RuleException("MALFORMED", "Enter a shorter branch name.");
            await Db.ExecuteAsync(
                $"UPDATE branch SET name={v["name"]},alert_phones={phones},updated_at=now() WHERE org_id={Org} AND id={id}",
                ct
            );
            return;
        }
        if (
            !TimeOnly.TryParseExact(v["opens"], "HH:mm", out var opens)
            || !TimeOnly.TryParseExact(v["closes"], "HH:mm", out var closes)
            || closes <= opens
        )
            throw new RuleException("MALFORMED", "Closing time must be after opening time.");
        if (
            !int.TryParse(v["capacity"], out var capacity)
            || capacity is < 1 or > 500
            || !int.TryParse(v["lead"], out var lead)
            || lead is < 0 or > 2880
        )
            throw new RuleException("MALFORMED", "Use a capacity from 1 to 500 and a lead time from 0 to 2,880 minutes.");
        var fee = Amount(v["fee"]);
        if (fee > PriceRules.Highest)
            throw new RuleException("MALFORMED", "Check the delivery fee.");
        await Db.ExecuteAsync(
            $"""
            INSERT INTO branch_fulfilment(org_id,branch_id,pickup,delivery,delivery_fee,opens,closes,slot_minutes,slot_capacity,lead_minutes)
            VALUES({Org},{id},{v["pickup"] == "yes"},{v["delivery"] == "yes"},{fee},{opens},{closes},{int.Parse(
                v["minutes"]
            )},{capacity},{lead})
            ON CONFLICT(org_id,branch_id) DO UPDATE SET pickup=excluded.pickup,delivery=excluded.delivery,
              delivery_fee=excluded.delivery_fee,opens=excluded.opens,closes=excluded.closes,slot_minutes=excluded.slot_minutes,
              slot_capacity=excluded.slot_capacity,lead_minutes=excluded.lead_minutes,updated_at=now()
            """,
            ct
        );
    }
}
