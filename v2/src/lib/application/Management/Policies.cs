using Shopper.Application.Customers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private static readonly DeskOption[] Documents =
    [
        new("ghana_card", "Ghana Card"),
        new("passport", "Passport"),
        new("voter_id", "Voter ID"),
        new("drivers_licence", "Driver’s licence"),
    ];

    private async Task<Section> PoliciesAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT name,credit_terms_days,credit_interest_bps,kyc_id_required,loyalty_enabled,loyalty_earn_bps,
              loyalty_point_value,loyalty_expiry_days,xmin::text,statement_schedule,statement_day,
              statement_channels,statement_min_balance,kyc_id_types FROM org WHERE id={Org}
            """,
            r =>
            {
                var days = r.GetInt32(1);
                var rate = r.GetInt32(2);
                var proof = r.GetBoolean(3);
                var loyalty = r.GetBoolean(4);
                var accepted = r.GetFieldValue<string[]>(13);
                var detail =
                    $"{days} days · {rate / 100m:0.##}% monthly interest · ID {(proof ? "required" : "optional")} · Points {(loyalty ? "on" : "off")}";
                return new DeskRow(
                    Org.ToString(),
                    r.GetString(0),
                    detail,
                    "",
                    r.GetString(8),
                    [
                        StatementAction(r.GetString(9), r.GetInt32(10), r.GetFieldValue<string[]>(11), r.GetInt64(12)),
                        new(
                            "credit",
                            "Credit terms",
                            [
                                new("days", "Days before payment is overdue", days.ToString()),
                                new("interest", "Monthly interest (basis points)", rate.ToString()),
                            ],
                            true
                        ),
                        new(
                            "kyc",
                            "Identity checks",
                            [
                                Choice(
                                    "proof",
                                    "Identity document",
                                    [new("yes", "Required"), new("no", "Optional")],
                                    proof ? "yes" : "no"
                                ),
                                .. Documents.Select(d =>
                                    Choice(
                                        d.Value,
                                        d.Label,
                                        [new("yes", "Accepted"), new("no", "Not accepted")],
                                        accepted.Contains(d.Value) ? "yes" : "no"
                                    )
                                ),
                            ],
                            true
                        ),
                        new(
                            "points",
                            "Loyalty points",
                            [
                                Choice(
                                    "on",
                                    "Earn and redeem",
                                    [new("yes", "Enabled"), new("no", "Paused")],
                                    loyalty ? "yes" : "no"
                                ),
                                new("earn", "Earn rate (basis points)", r.GetInt32(5).ToString()),
                                new("value", "Value per point", Money.ToInput(r.GetInt64(6)), "money"),
                                new("expiry", "Days until expiry (0 for never)", r.GetInt32(7).ToString()),
                            ],
                            true
                        ),
                    ]
                );
            },
            ct
        );
        return new(
            "These changes apply across the shop, including existing accounts. 100 basis points equals 1%. Pausing points preserves balances.",
            [],
            rows
        );
    }

    private async Task PolicyAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var v = edit.Values;
        int Whole(string key, int max) =>
            int.TryParse(v[key], out var n) && n >= 0 && n <= max
                ? n
                : throw new RuleException("MALFORMED", $"Enter a whole number between 0 and {max}.");
        if (edit.Action == "statements")
        {
            await ScheduleAsync(scope, v, ct);
            return;
        }
        if (edit.Action == "kyc")
        {
            var types = Documents.Where(d => v[d.Value] == "yes").Select(d => d.Value).ToArray();
            if (v["proof"] == "yes" && types.Length == 0)
                throw new RuleException("MALFORMED", "Choose accepted document types before requiring ID.");
            await Db.ExecuteAsync(
                $"UPDATE org SET kyc_id_required={v["proof"] == "yes"},kyc_id_types={types},updated_at=now() WHERE id={Org}",
                ct
            );
            return;
        }
        if (edit.Action == "points")
        {
            var settings = new LoyaltySettings(v["on"] == "yes", Whole("earn", 10000), Amount(v["value"]), Whole("expiry", 3650));
            await LoyaltyProgramme.ApplyAsync(scope, settings, ct);
            return;
        }
        await Db.ExecuteAsync(
            $"""
            UPDATE org SET credit_terms_days={Whole("days", 3650)},credit_interest_bps={Whole("interest", 10000)},updated_at=now()
            WHERE id={Org}
            """,
            ct
        );
        await AccountWakes.EveryoneAsync(scope, ct);
    }

    private async Task<Section> AgeingAsync(CancellationToken ct)
    {
        var end = new DateTimeOffset(Day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var accounts = await Db.QueryAsync(
            $"""
            SELECT c.id,c.name,c.phone,o.credit_terms_days,sum(e.amount)::bigint FROM customer c
            JOIN org o ON o.id=c.org_id JOIN credit_entry e ON e.org_id=c.org_id AND e.customer_id=c.id AND e.occurred_at<{end}
            WHERE c.org_id={Org} AND (c.name ILIKE {Pattern} OR c.phone ILIKE {Pattern})
            GROUP BY c.id,o.credit_terms_days HAVING sum(e.amount)>0 ORDER BY sum(e.amount) DESC,c.id LIMIT {Limit} OFFSET {Offset}
            """,
            r => (Id: r.GetGuid(0), Name: r.GetString(1), Phone: r.GetString(2), Terms: r.GetInt32(3), Balance: r.GetInt64(4)),
            ct
        );
        var ids = accounts.Select(a => a.Id).ToArray();
        var lines = await Db.QueryAsync(
            $"""
            SELECT customer_id,kind,amount,occurred_at,reason FROM credit_entry
            WHERE org_id={Org} AND customer_id=ANY({ids}) AND occurred_at<{end}
            """,
            r => (Id: r.GetGuid(0), Line: new CreditLine(r.GetString(1), r.GetInt64(2), r.Time(3), r.Text(4))),
            ct
        );
        var history = lines.ToLookup(x => x.Id, x => x.Line);
        return new(
            "Outstanding balances at the end of the selected day. Overdue principal uses current terms and oldest debts first.",
            [],
            [
                .. accounts.Select(a => new DeskRow(
                    a.Id.ToString(),
                    a.Name,
                    $"{a.Phone} · Overdue {Money.Format(AccountDates.Overdue(history[a.Id].ToArray(), a.Terms, end.AddTicks(-1)))}",
                    Money.Format(a.Balance),
                    "",
                    []
                )),
            ]
        );
    }
}
