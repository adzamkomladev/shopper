using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> ProductsAsync(CancellationToken ct)
    {
        var start = Day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = start.AddDays(1);
        var rows = await Db.QueryAsync(
            $"""
            WITH activity AS (
                SELECT s.branch_id,l.product_id,s.id AS document,false AS returned,
                    (l.payload->'tax'->>'quantityThousandths')::bigint AS quantity
                FROM sale_line l JOIN sale s ON s.org_id=l.org_id AND s.id=l.sale_id
                WHERE l.org_id={Org} AND s.occurred_at>={start} AND s.occurred_at<{end}
                UNION ALL
                SELECT r.branch_id,l.product_id,r.id,true,l.quantity_thousandths
                FROM refund_line l JOIN refund r ON r.org_id=l.org_id AND r.id=l.refund_id
                WHERE l.org_id={Org} AND r.occurred_at>={start} AND r.occurred_at<{end}
                UNION ALL
                SELECT branch_id,product_id,order_id,kind='refund',(tax->>'quantityThousandths')::bigint
                FROM order_report_line WHERE org_id={Org} AND occurred_at>={start} AND occurred_at<{end}
            )
            SELECT p.id,p.name,p.sku,p.base_unit,count(DISTINCT a.document) FILTER (WHERE NOT a.returned),
                coalesce(sum(a.quantity) FILTER (WHERE NOT a.returned),0)::bigint,
                coalesce(sum(a.quantity) FILTER (WHERE a.returned),0)::bigint
            FROM activity a JOIN product p ON p.org_id={Org} AND p.id=a.product_id
            WHERE (cardinality({Branches})=0 OR a.branch_id=ANY({Branches}))
              AND (p.name ILIKE {Pattern} OR p.sku ILIKE {Pattern})
            GROUP BY p.id ORDER BY 6 DESC,p.id LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                r.GetString(1),
                $"{r.GetString(2)} · {r.GetInt64(4)} sales"
                    + (r.GetInt64(6) == 0 ? "" : $" · {Quantity.Format(r.GetInt64(6))} returned"),
                $"{Quantity.Format(r.GetInt64(5))} {r.GetString(3)}",
                "",
                []
            ),
            ct
        );
        return new("Till and online units sold before returns. Returns are shown on the day they were recorded.", [], rows);
    }

    private async Task<Section> StatementsAsync(CancellationToken ct)
    {
        var first = new DateOnly(Day.Year, Day.Month, 1);
        var balances = await Db.QueryAsync(
            $"""
            SELECT a.type,coalesce(sum(l.amount),0)::bigint FROM ledger_account a
            LEFT JOIN journal_line l ON l.org_id=a.org_id AND l.account_id=a.id AND l.posted_on<={Day}
              AND (a.type NOT IN ('income','expense') OR l.posted_on>={first})
            WHERE a.org_id={Org} GROUP BY a.type
            """,
            r => (Type: r.GetString(0), Value: r.GetInt64(1)),
            ct
        );
        var byType = balances.ToDictionary(b => b.Type, b => b.Value);
        var income = Money.Subtract(0, byType.GetValueOrDefault("income"));
        var expense = byType.GetValueOrDefault("expense");
        var assets = byType.GetValueOrDefault("asset");
        var liabilities = Money.Subtract(0, byType.GetValueOrDefault("liability"));
        var equity = Money.Subtract(0, byType.GetValueOrDefault("equity"));
        var month = $"{first:dd MMM} – {Day:dd MMM yyyy}";
        var end = $"As at {Day:dd MMM yyyy}";
        var rows = new[]
        {
            Info("Income", month, Money.Format(income)),
            Info("Expenses", month, Money.Format(expense)),
            Info("Net income", month, Money.Format(Money.Subtract(income, expense))),
            Info("Assets", end, Money.Format(assets)),
            Info("Liabilities", end, Money.Format(liabilities)),
            Info("Posted equity", end, Money.Format(equity)),
            Info("Unclosed earnings", end, Money.Format(Money.Subtract(Money.Subtract(assets, liabilities), equity))),
        };
        return new(
            "Month to date and financial position from posted entries. Open Finance for balances by account.",
            [],
            [.. rows.Where(r => r.Title.Contains(Search, StringComparison.OrdinalIgnoreCase))]
        );
    }

    private async Task<Section> ReturnsAsync(CancellationToken ct)
    {
        var first = new DateOnly(Day.Year, Day.Month, 1);
        var period = Day.ToString("yyyy-MM");
        var saved = await Db.FirstAsync(
            $"""
            SELECT id,input_vat,input_nhil,input_getfund,xmin::text FROM vat_return WHERE org_id={Org}
              AND CASE WHEN {Target}::text IS NULL THEN period={period} ELSE id::text={Target} END
            """,
            r => new
            {
                Id = r.GetGuid(0),
                Vat = r.GetInt64(1),
                Nhil = r.GetInt64(2),
                Getfund = r.GetInt64(3),
                Version = r.GetString(4),
            },
            ct
        );
        var output = await Db.QueryAsync(
            $"""
            SELECT a.system_key,-sum(l.amount)::bigint FROM journal_line l
            JOIN ledger_account a ON a.org_id=l.org_id AND a.id=l.account_id
            WHERE l.org_id={Org} AND l.posted_on>={first} AND l.posted_on<{first.AddMonths(1)}
              AND a.system_key IN ('vat','nhil','getfund','covid') GROUP BY a.system_key
            """,
            r => (Key: r.GetString(0), Amount: r.GetInt64(1)),
            ct
        );
        var amounts = output.ToDictionary(x => x.Key, x => x.Amount);
        var rows = new List<DeskRow>();
        foreach (
            var (key, title, input) in new[]
            {
                ("vat", "VAT", saved?.Vat ?? 0),
                ("nhil", "NHIL", saved?.Nhil ?? 0),
                ("getfund", "GETFund", saved?.Getfund ?? 0),
                ("covid", "COVID", 0L),
            }
        )
        {
            var posted = amounts.GetValueOrDefault(key);
            rows.Add(
                Info(
                    title,
                    $"Output {Money.Format(posted)} · Input {Money.Format(input)}",
                    Money.Format(Money.Subtract(posted, input))
                )
            );
        }
        DeskField[] fields =
        [
            new("vat", "Input VAT", Money.ToInput(saved?.Vat ?? 0), "money"),
            new("nhil", "Input NHIL", Money.ToInput(saved?.Nhil ?? 0), "money"),
            new("getfund", "Input GETFund", Money.ToInput(saved?.Getfund ?? 0), "money"),
        ];
        if (saved != null)
            rows.Add(
                new(
                    saved.Id.ToString(),
                    period,
                    "Recorded inputs",
                    "",
                    saved.Version,
                    [new("edit", "Correct inputs", fields, true)]
                )
            );
        return new(
            $"Net amounts for {period} from posted taxes less recorded inputs. This worksheet does not file a return.",
            saved == null ? [new("input", "Record inputs", [new("period", "Month (YYYY-MM)", period), .. fields], true)] : [],
            rows
        );
    }

    private async Task ReturnAsync(DeskEdit edit, CancellationToken ct)
    {
        var v = edit.Values;
        var vat = Amount(v["vat"]);
        var nhil = Amount(v["nhil"]);
        var fund = Amount(v["getfund"]);
        if (edit.Action == "input")
        {
            var month = Date(v["period"] + "-01");
            await Db.ExecuteAsync(
                $"""
                INSERT INTO vat_return(id,org_id,period,input_vat,input_nhil,input_getfund)
                VALUES({edit.RequestId},{Org},{month.ToString("yyyy-MM")},{vat},{nhil},{fund})
                """,
                ct
            );
            return;
        }
        await Db.ExecuteAsync(
            $"""
            UPDATE vat_return SET input_vat={vat},input_nhil={nhil},input_getfund={fund},updated_at=now()
            WHERE org_id={Org} AND id={Guid.Parse(edit.Id)}
            """,
            ct
        );
    }
}
