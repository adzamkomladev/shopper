using Npgsql;
using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Persistence;

namespace Shopper.Application.Reports;

public sealed record SaleRow(
    Guid Id,
    string? Receipt,
    DateTimeOffset At,
    string Register,
    string Surface,
    string Cashier,
    int Items,
    string Tenders,
    long Total
);

/// <summary>The ledger's figures for the day; a report never adds sales up a second way.</summary>
public sealed record DayTotals(long Takings, long SalesBeforeTax, long Tax, long Rounding, long PaidWithPoints, int Count);

public sealed class TradingDay(Guid orgId, Guid[] branches, DateOnly day)
{
    private DateTimeOffset Start => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    public Task<List<SaleRow>> RowsAsync(NpgsqlConnection db, int limit, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT s.id, s.receipt_number, s.occurred_at, d.name, d.surface, u.name,
              (SELECT count(*)::int FROM sale_line l WHERE l.org_id = s.org_id AND l.sale_id = s.id),
              (SELECT string_agg(DISTINCT t.kind, ',' ORDER BY t.kind) FROM sale_tender t WHERE t.org_id = s.org_id AND t.sale_id = s.id),
              s.total
            FROM sale s JOIN device d ON d.org_id = s.org_id AND d.id = s.device_id
            JOIN "user" u ON u.org_id = s.org_id AND u.id = s.cashier_id
            WHERE s.org_id = {orgId} AND (cardinality({branches}) = 0 OR s.branch_id = ANY({branches}))
              AND s.occurred_at >= {Start} AND s.occurred_at < {Start.AddDays(1)}
            ORDER BY s.occurred_at DESC, s.id DESC LIMIT {limit}
            """,
            r => new SaleRow(
                r.GetGuid(0),
                r.Text(1),
                r.Time(2),
                r.GetString(3),
                r.GetString(4),
                r.GetString(5),
                r.GetInt32(6),
                r.Text(7) ?? "",
                r.GetInt64(8)
            ),
            ct
        );

    public async Task<DayTotals> TotalsAsync(NpgsqlConnection db, CancellationToken ct)
    {
        // A sale uploaded after a ledger lock posts later, but still belongs to the day the till sold it.
        var accounts = await db.QueryAsync(
            $"""
            SELECT a.system_key, sum(l.amount)::bigint FROM journal_line l
            JOIN journal_entry e ON e.org_id = l.org_id AND e.id = l.entry_id
            JOIN ledger_account a ON a.org_id = l.org_id AND a.id = l.account_id
            WHERE l.org_id = {orgId} AND e.posted_on >= {day} AND e.source = 'sale' AND a.system_key IS NOT NULL
              AND e.occurred_at >= {Start} AND e.occurred_at < {Start.AddDays(1)}
              AND (cardinality({branches}) = 0 OR e.branch_id = ANY({branches}))
            GROUP BY 1
            """,
            r => (Key: r.GetString(0), Sum: r.GetInt64(1)),
            ct
        );
        long Of(params string[] keys) => Money.Sum(accounts.Where(a => keys.Contains(a.Key)).Select(a => a.Sum));
        // A fully discounted sale can have no journal entry at all.
        var count = await db.FirstAsync(
            $"""
            SELECT count(*)::int FROM sale WHERE org_id = {orgId}
              AND occurred_at >= {Start} AND occurred_at < {Start.AddDays(1)}
              AND (cardinality({branches}) = 0 OR branch_id = ANY({branches}))
            """,
            r => r.GetInt32(0),
            ct
        );
        return new DayTotals(
            Of("cash_drawer", "momo_clearing", "card_clearing", "receivables"),
            -Of("sales"),
            -Of("vat", "nhil", "getfund", "covid"),
            -Of("rounding"),
            // The loyalty posting nets redemptions against new points. Rewards offsets only the new points.
            Of("loyalty", "rewards"),
            count
        );
    }

    /// <summary>The stored receipt. It is shown as it was made, never worked out again.</summary>
    public static async Task<ReceiptDocument?> ReceiptAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid[] branches,
        Guid saleId,
        CancellationToken ct
    ) =>
        await db.FirstAsync(
            $"""
            SELECT receipt::text FROM sale WHERE org_id = {orgId} AND id = {saleId}
              AND (cardinality({branches}) = 0 OR branch_id = ANY({branches}))
            """,
            r => StoredReceipts.Read(r.GetString(0)),
            ct
        );
}
