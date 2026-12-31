using Npgsql;
using Shopper.Application.Catalogue;
using Shopper.Domain.Customers;
using Shopper.Persistence;

namespace Shopper.Application.Customers;

/// <param name="Balance">What they owe; below zero the shop holds their deposit.</param>
public sealed record CustomerRow(
    Guid Id,
    string Name,
    string Phone,
    string Kind,
    string? BusinessName,
    long Balance,
    long Limit,
    int Points,
    DateTimeOffset? LastSale,
    bool Archived,
    bool HasTin
);

/// <param name="What">charge, payment, credit_note, interest or transfer for money; earn, redeem, reverse or expire for points.</param>
/// <param name="SaleId">The sale behind it, when there is one.</param>
public sealed record AccountEntry(
    Guid Id,
    string What,
    long? Amount,
    int? Points,
    DateTimeOffset At,
    string? Detail,
    Guid? SaleId,
    string? By
);

public sealed record CustomerFile(Customer Customer, AccountView Account, bool Verified, IReadOnlyList<AccountEntry> Entries);

public static class CustomerList
{
    public const int PageSize = 50;
    private const int Entries = 30;

    /// <summary>Matches every word against either name, or the digits against the phone. Archived ones only when searched for.</summary>
    public static Task<List<CustomerRow>> SearchAsync(
        NpgsqlConnection db,
        Guid orgId,
        string? search,
        int limit,
        bool sellableOnly,
        CancellationToken ct
    )
    {
        var text = (search ?? "").Trim();
        var words = SearchText.Words(text);
        var phone = string.Concat(text.Where(char.IsAsciiDigit)) is { Length: >= 3 } digits
            ? $"%{(digits.StartsWith("233", StringComparison.Ordinal) ? digits[3..] : digits)}%"
            : null;
        return db.QueryAsync(
            $"""
            SELECT c.id, c.name, c.phone, c.kind, c.business_name,
              coalesce((SELECT sum(amount) FROM credit_entry e WHERE e.org_id = c.org_id AND e.customer_id = c.id), 0)::bigint,
              c.credit_limit,
              coalesce((SELECT sum(points) FROM loyalty_entry l WHERE l.org_id = c.org_id AND l.customer_id = c.id), 0)::int,
              (SELECT max(occurred_at) FROM sale s WHERE s.org_id = c.org_id AND s.customer_id = c.id), c.archived_at IS NOT NULL, c.tin IS NOT NULL
            FROM customer c WHERE c.org_id = {orgId} AND c.merged_into_id IS NULL
              AND (c.archived_at IS NULL OR ({text.Length > 0} AND NOT {sellableOnly}))
              AND ({words.Length == 0} OR (c.name || ' ' || coalesce(c.business_name, '')) ILIKE ALL({words})
                OR c.phone LIKE {phone} OR upper(c.tin) = upper({text}))
            ORDER BY c.archived_at IS NOT NULL, coalesce(c.business_name, c.name), c.id LIMIT {limit}
            """,
            r => new CustomerRow(
                r.GetGuid(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.Text(4),
                r.GetInt64(5),
                r.GetInt64(6),
                r.GetInt32(7),
                r.Maybe<DateTimeOffset>(8),
                r.GetBoolean(9),
                r.GetBoolean(10)
            ),
            ct
        );
    }

    public static async Task<CustomerFile> OpenAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid[] branches,
        Guid id,
        CancellationToken ct
    )
    {
        var (customer, account) = await CustomerReader.AccountAsync(db, orgId, id, ct);
        var verified = await db.FirstAsync(
            $"SELECT kyc_verified_at IS NOT NULL FROM customer WHERE org_id = {orgId} AND id = {id}",
            r => r.GetBoolean(0),
            ct
        );
        var entries = await db.QueryAsync(
            $"""
            SELECT e.id, e.what, e.amount, e.points, e.occurred_at, coalesce(e.detail, s.receipt_number),
              CASE WHEN cardinality({branches}) = 0 OR s.branch_id = ANY({branches}) THEN s.id END, u.name FROM (
              SELECT id, kind AS what, amount, NULL::int AS points, occurred_at, coalesce(method, reason, period) AS detail,
                sale_id, actor_id, org_id FROM credit_entry WHERE org_id = {orgId} AND customer_id = {id}
              UNION ALL
              SELECT id, reason, NULL, points, occurred_at, NULL, sale_id, actor_id, org_id
              FROM loyalty_entry WHERE org_id = {orgId} AND customer_id = {id}) e
            LEFT JOIN sale s ON s.org_id = e.org_id AND s.id = e.sale_id
            LEFT JOIN "user" u ON u.org_id = e.org_id AND u.id = e.actor_id
            ORDER BY e.occurred_at DESC, e.id DESC LIMIT {Entries}
            """,
            r => new AccountEntry(
                r.GetGuid(0),
                r.GetString(1),
                r.Maybe<long>(2),
                r.Maybe<int>(3),
                r.Time(4),
                r.Text(5),
                r.Maybe<Guid>(6),
                r.Text(7)
            ),
            ct
        );
        return new CustomerFile(customer, account, verified, entries);
    }
}
