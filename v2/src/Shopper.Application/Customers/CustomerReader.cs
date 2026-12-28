using Npgsql;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence;

namespace Shopper.Application.Customers;

public static class CustomerReader
{
    public static Task<bool> HasTwinAsync(NpgsqlConnection db, Customer customer, CancellationToken ct) =>
        db.FirstAsync(
            $"""
            SELECT EXISTS (SELECT 1 FROM customer WHERE org_id = {customer.OrgId} AND id <> {customer.Id}
              AND archived_at IS NULL AND merged_into_id IS NULL AND phone = {customer.Phone}
              AND coalesce(business_name, name) = {customer.BusinessName ?? customer.Name})
            """,
            r => r.GetBoolean(0),
            ct
        );

    /// <summary>Every customer a till may sell to. Archived and merged ones leave the till.</summary>
    public static Task<List<Customer>> ActiveAsync(NpgsqlConnection db, Guid orgId, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT id, org_id, name, phone, kind, business_name, tin, version, archived_at, merged_into_id FROM customer
            WHERE org_id = {orgId} AND archived_at IS NULL AND merged_into_id IS NULL ORDER BY id
            """,
            Read,
            ct
        );

    /// <param name="hold">Keeps the row until the command ends, so its balance cannot move between the check and the write.</param>
    public static async Task<Customer?> FindAsync(NpgsqlConnection db, Guid orgId, Guid id, bool hold, CancellationToken ct)
    {
        if (hold)
            await db.ExecuteAsync($"SELECT 1 FROM customer WHERE org_id = {orgId} AND id = {id} FOR UPDATE", ct);
        return await db.FirstAsync(
            $"""
            SELECT id, org_id, name, phone, kind, business_name, tin, version, archived_at, merged_into_id FROM customer
            WHERE org_id = {orgId} AND id = {id}
            """,
            Read,
            ct
        );
    }

    public static async Task<Customer> RequireAsync(NpgsqlConnection db, Guid orgId, Guid id, bool hold, CancellationToken ct) =>
        await FindAsync(db, orgId, id, hold, ct) ?? throw new RuleException("NOT_FOUND", "This shop has no such customer.");

    /// <summary>
    /// The customer someone merged away now lives on. A damaged chain that loops or ends nowhere stops at the last good one.
    /// </summary>
    public static async Task<Customer> WinnerAsync(NpgsqlConnection db, Customer start, CancellationToken ct)
    {
        var current = start;
        var seen = new HashSet<Guid> { start.Id };
        while (current.MergedIntoId is { } next && seen.Add(next))
        {
            if (await FindAsync(db, current.OrgId, next, false, ct) is not { } found)
                break;
            current = found;
        }
        return current;
    }

    /// <summary>Whose ledger an entry for <paramref name="id"/> goes to now.</summary>
    public static async Task<Guid> CurrentIdAsync(NpgsqlConnection db, Guid orgId, Guid id, CancellationToken ct) =>
        await FindAsync(db, orgId, id, false, ct) is { } found ? (await WinnerAsync(db, found, ct)).Id : id;

    /// <summary>
    /// What the customer may spend now: limit, less what they owe, less what other registers hold. They may buy on account
    /// when verified with a limit, or while the shop holds their deposit.
    /// </summary>
    public static async Task<(Customer Customer, AccountView Account)> AccountAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid id,
        CancellationToken ct,
        bool hold = false
    )
    {
        var customer = await RequireAsync(db, orgId, id, hold, ct);
        var account = await db.FirstAsync(
            $"""
            SELECT c.credit_limit, c.kyc_verified_at IS NOT NULL,
              coalesce((SELECT sum(amount) FROM credit_entry e WHERE e.org_id = c.org_id AND e.customer_id = c.id), 0)::bigint,
              coalesce((SELECT sum(h.amount) FROM account_hold h WHERE h.org_id = c.org_id AND h.customer_id = c.id
                AND h.kind = 'credit' AND h.status = 'held' AND h.created_at > now() - interval '1 hour'), 0)::bigint,
              coalesce((SELECT sum(points) FROM loyalty_entry l WHERE l.org_id = c.org_id AND l.customer_id = c.id), 0)::int,
              o.loyalty_point_value, o.loyalty_enabled
            FROM customer c JOIN org o ON o.id = c.org_id WHERE c.org_id = {orgId} AND c.id = {id}
            """,
            r =>
            {
                var (limit, verified, balance, held) = (r.GetInt64(0), r.GetBoolean(1), r.GetInt64(2), r.GetInt64(3));
                return new AccountView(
                    limit,
                    balance,
                    held,
                    Math.Max(0, Money.Subtract(Money.Subtract(limit, balance), held)),
                    customer is { ArchivedAt: null, MergedIntoId: null } && ((verified && limit > 0) || balance < 0),
                    r.GetInt32(4),
                    r.GetInt64(5),
                    r.GetBoolean(6)
                );
            },
            ct
        );
        return (customer, account!);
    }

    internal static Customer Read(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0),
            r.GetGuid(1),
            r.GetString(2),
            r.GetString(3),
            r.GetString(4),
            r.Text(5),
            r.Text(6),
            r.GetInt32(7),
            r.Maybe<DateTimeOffset>(8),
            r.Maybe<Guid>(9)
        );
}
