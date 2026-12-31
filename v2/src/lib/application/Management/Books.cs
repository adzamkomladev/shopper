using Shopper.Application.Ledger;
using Shopper.Application.Reports;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> ReportsAsync(CancellationToken ct)
    {
        var branches = await Db.QueryAsync(
            $"""
            SELECT b.id,b.name,s.name FROM branch b JOIN store s ON s.org_id=b.org_id AND s.id=b.store_id
            WHERE b.org_id={Org} AND (cardinality({Branches})=0 OR b.id=ANY({Branches}))
              AND (b.name ILIKE {Pattern} OR s.name ILIKE {Pattern}) ORDER BY s.name,b.name,b.id LIMIT {Limit} OFFSET {Offset}
            """,
            r => (Id: r.GetGuid(0), Name: r.GetString(1), Store: r.GetString(2)),
            ct
        );
        var rows = new List<DeskRow>();
        foreach (var branch in branches)
        {
            var day = new TradingDay(Org, [branch.Id], Day);
            var totals = await day.TotalsAsync(Db, ct);
            var compare = await DayComparison.ReadAsync(Db, Org, [branch.Id], Day, ct);
            var warning =
                compare.Missing.Length == 0
                    ? ""
                    : $" · {compare.Missing.Length} tills missing a close · {string.Join(", ", compare.Missing)}";
            var detail =
                $"{totals.Count} sales · Tax {Money.Format(totals.Tax)} · Z reports {Money.Format(compare.ZTotal)}"
                + $" · Difference {Money.Format(compare.Difference)}{warning}";
            rows.Add(Info($"{branch.Store} · {branch.Name}", detail, Money.Format(compare.Journal)));
        }
        return new(
            "Register sales before refunds, including points. Compare with Z reports closed that day. Check unmatched shifts and late uploads.",
            [],
            rows
        );
    }

    private async Task<Section> FinanceAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT a.code,a.name,a.type,coalesce(sum(l.amount),0)::bigint FROM ledger_account a
            LEFT JOIN journal_line l ON l.org_id=a.org_id AND l.account_id=a.id AND l.posted_on<={Day}
            WHERE a.org_id={Org} AND (a.name ILIKE {Pattern} OR a.code ILIKE {Pattern})
            GROUP BY a.id ORDER BY a.code LIMIT {Limit} OFFSET {Offset}
            """,
            r => Info($"{r.GetString(0)} · {r.GetString(1)}", r.GetString(2), Money.Format(r.GetInt64(3))),
            ct
        );
        var actions = new List<DeskAction>();
        var locked = await Db.FirstAsync($"SELECT ledger_locked_through FROM org WHERE id={Org}", r => r.Maybe<DateOnly>(0), ct);
        if (May("ledger.write") && !(locked >= Accra.Day(DateTimeOffset.UtcNow)))
        {
            var options = await Db.QueryAsync(
                $"""
                SELECT system_key,name FROM ledger_account WHERE org_id={Org} AND system_key IS NOT NULL AND archived_at IS NULL
                ORDER BY code
                """,
                r => new DeskOption(r.GetString(0), r.GetString(1)),
                ct
            );
            if (options.Count >= 2)
                actions.Add(
                    new(
                        "transfer",
                        "Post journal entry",
                        [
                            Choice("debit", "Debit", [.. options]),
                            Choice("credit", "Credit", [.. options], options[1].Value),
                            new("amount", "Amount", Kind: "money"),
                            new("memo", "Memo"),
                        ],
                        true
                    )
                );
        }
        if (May("ledger.lock"))
            actions.Add(new("lock", "Close books", [new("day", "Lock through", Day.ToString("yyyy-MM-dd"), "date")], true));
        var lockNote = locked is null ? "" : $" Locked through {locked:yyyy-MM-dd}.";
        return new(
            $"Balances through {Day:yyyy-MM-dd}. Credits are negative. New entries post today.{lockNote}",
            [.. actions],
            rows
        );
    }

    private async Task BooksAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var v = edit.Values;
        if (edit.Action == "lock")
        {
            var day = Date(v["day"]);
            if (day > Accra.Day(DateTimeOffset.UtcNow))
                throw new RuleException("MALFORMED", "Choose today or an earlier date.");
            if (
                await Db.ExecuteAsync(
                    $"""
                    UPDATE org SET ledger_locked_through={day} WHERE id={Org}
                      AND (ledger_locked_through IS NULL OR ledger_locked_through<{day})
                    """,
                    ct
                ) == 0
            )
                throw Conflict();
            return;
        }
        var amount = Amount(v["amount"]);
        if (amount <= 0 || v["debit"] == v["credit"])
            throw new RuleException("MALFORMED", "Select two different accounts and enter a positive amount.");
        await Journal.PostAsync(
            scope,
            new JournalEntry("manual", edit.RequestId, DateTimeOffset.UtcNow, null, v["memo"]),
            [new(v["debit"], amount), new(v["credit"], -amount)],
            ct
        );
    }

    private async Task<Section> JournalAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT e.id,e.source,e.memo,a.name,l.amount FROM journal_line l
            JOIN journal_entry e ON e.org_id=l.org_id AND e.id=l.entry_id
            JOIN ledger_account a ON a.org_id=l.org_id AND a.id=l.account_id
            WHERE l.org_id={Org} AND l.posted_on={Day} AND (e.memo ILIKE {Pattern} OR a.name ILIKE {Pattern} OR e.id::text ILIKE {Pattern})
            ORDER BY e.created_at DESC,e.id,l.id LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString() + r.GetString(3),
                r.GetString(3),
                $"{r.GetString(1)} · {r.GetString(2)} · {r.GetGuid(0)}",
                Money.Format(r.GetInt64(4)),
                "",
                []
            ),
            ct
        );
        return new("Posted entries for this day. Positive amounts are debits. Search by account, memo or entry ID.", [], rows);
    }

    private async Task<Section> AuditAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT a.id,a.command,a.chain_seq,a.created_at,a.hash,u.name,a.entity,a.entity_id,a.payload->>'action'
            FROM audit_log a LEFT JOIN "user" u ON u.org_id=a.org_id AND u.id=a.actor_id
            WHERE a.org_id={Org} AND a.created_at>=({Day}::date::timestamp AT TIME ZONE 'UTC')
              AND a.created_at<({Day.AddDays(1)}::date::timestamp AT TIME ZONE 'UTC')
              AND (a.command ILIKE {Pattern} OR u.name ILIKE {Pattern} OR a.entity ILIKE {Pattern})
            ORDER BY a.chain_seq DESC LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                $"{r.GetString(1)} · {r.Text(8)}",
                $"{r.Text(5) ?? "System"} · {r.Text(6)} {r.Maybe<Guid>(7)}\n{r.Text(4)}",
                $"#{r.Maybe<long>(2)} · {r.Time(3):HH:mm:ss}",
                "",
                []
            ),
            ct
        );
        return new("Recorded changes, newest first. Search for a command, staff name or type of record.", [], rows);
    }
}
