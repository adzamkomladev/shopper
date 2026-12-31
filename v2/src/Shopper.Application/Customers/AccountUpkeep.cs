using System.Globalization;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Ledger;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Ledger;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

/// <summary>
/// What an account needs with the passing of time: a month's interest on what is overdue, and points that lapse. Each is
/// posted once, whoever asks and however often.
/// </summary>
public sealed class AccountUpkeep(CommandRunner commands, NpgsqlDataSource source)
{
    private sealed record Account(
        bool Open,
        int InterestBps,
        int TermsDays,
        int ExpiryDays,
        IReadOnlyList<CreditLine> Credit,
        IReadOnlyList<PointsLine> Points
    )
    {
        public DateTimeOffset? NextInterest => InterestBps > 0 ? AccountDates.NextInterest(Credit, TermsDays) : null;

        public IEnumerable<PointsLot> LiveLots => ExpiryDays > 0 ? AccountDates.LiveLots(Points, ExpiryDays) : [];

        public DateTimeOffset LapsesAt(PointsLot lot) => lot.At.AddDays(ExpiryDays);

        /// <summary>The next moment something must be posted, perhaps already past. Null when nothing is coming.</summary>
        public DateTimeOffset? Due => Open ? LiveLots.Select(l => (DateTimeOffset?)LapsesAt(l)).Append(NextInterest).Min() : null;
    }

    public async Task<DateTimeOffset?> NextDueAsync(Guid orgId, Guid customerId, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return (await ReadAsync(db, orgId, customerId, ct))?.Due;
    }

    /// <summary>Posts everything due by <paramref name="now"/>, oldest month first.</summary>
    /// <returns>How many entries were posted.</returns>
    public Task<int> PostDueAsync(CommandContext context, Guid customerId, DateTimeOffset now, CancellationToken ct) =>
        commands.RunAsync(
            "customer.account.upkeep",
            context,
            async scope =>
            {
                await CustomerReader.RequireAsync(scope.Db, scope.OrgId, customerId, true, ct);
                var account = (await ReadAsync(scope.Db, scope.OrgId, customerId, ct))!;
                if (!account.Open)
                    return new Outcome<int>(0, null);
                var posted = new JsonArray();
                while (account.NextInterest is { } month && month <= now)
                {
                    posted.Add(await ChargeAsync(scope, customerId, account, month, ct));
                    account = (await ReadAsync(scope.Db, scope.OrgId, customerId, ct))!;
                }
                foreach (var lot in account.LiveLots.Where(l => account.LapsesAt(l) <= now).ToList())
                    posted.Add(await LapseAsync(scope, customerId, lot, account, ct));
                if (posted.Count > 0)
                    await AccountWakes.ShowAsync(scope, ct);
                var audit = new JsonObject { ["id"] = customerId.ToString(), ["posted"] = posted };
                return new Outcome<int>(
                    posted.Count,
                    posted.Count == 0 ? null : new AuditDetails(audit) { Entity = "customer", EntityId = customerId }
                );
            },
            ct
        );

    private static async Task<JsonNode> ChargeAsync(
        CommandScope scope,
        Guid customerId,
        Account account,
        DateTimeOffset month,
        CancellationToken ct
    )
    {
        // Every overdue month moves the ledger on, even when a tiny debt's interest rounds to nothing.
        var owed = AccountDates.Overdue(account.Credit, account.TermsDays, month);
        var amount = Math.Max(1, Money.MulRate(owed, account.InterestBps));
        var (id, period) = (Guid.CreateVersion7(), month.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO credit_entry (id, org_id, customer_id, kind, amount, period, occurred_at)
            VALUES ({id}, {scope.OrgId}, {customerId}, {CreditLine.Interest}, {amount}, {period}, {month})
            """,
            ct
        );
        var entry = new JournalEntry("credit", id, month, null, "Interest on account");
        await Journal.PostAsync(scope, entry, AccountPostings.Interest(amount), ct);
        return new JsonObject { ["interest"] = amount, ["period"] = period };
    }

    private static async Task<JsonNode> LapseAsync(
        CommandScope scope,
        Guid customerId,
        PointsLot lot,
        Account account,
        CancellationToken ct
    )
    {
        var (id, at) = (Guid.CreateVersion7(), account.LapsesAt(lot));
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO loyalty_entry (id, org_id, customer_id, reason, points, lot_id, occurred_at)
            VALUES ({id}, {scope.OrgId}, {customerId}, 'expire', {-lot.Left}, {lot.Id}, {at})
            """,
            ct
        );
        var pointValue = await scope.Db.FirstAsync(
            $"SELECT point_value FROM loyalty_entry WHERE org_id = {scope.OrgId} AND id = {lot.Id}",
            r => r.Maybe<long>(0),
            ct
        );
        var entry = new JournalEntry("loyalty", id, at, null, "Points expired");
        await Journal.PostAsync(scope, entry, AccountPostings.Expired(Loyalty.Worth(lot.Left, pointValue ?? 0)), ct);
        return new JsonObject { ["expired"] = lot.Left, ["lotId"] = lot.Id.ToString() };
    }

    private static async Task<Account?> ReadAsync(NpgsqlConnection db, Guid orgId, Guid customerId, CancellationToken ct)
    {
        var account = await db.FirstAsync(
            $"""
            SELECT c.archived_at IS NULL, o.credit_interest_bps, o.credit_terms_days,
              CASE WHEN o.loyalty_enabled THEN o.loyalty_expiry_days ELSE 0 END
            FROM customer c JOIN org o ON o.id = c.org_id WHERE c.org_id = {orgId} AND c.id = {customerId}
            """,
            r => new Account(r.GetBoolean(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), [], []),
            ct
        );
        if (account is null)
            return null;
        var credit = await db.QueryAsync(
            $"SELECT kind, amount, occurred_at, reason FROM credit_entry WHERE org_id = {orgId} AND customer_id = {customerId}",
            r => new CreditLine(r.GetString(0), r.GetInt64(1), r.Time(2), r.Text(3)),
            ct
        );
        var points = await db.QueryAsync(
            $"SELECT id, reason, points, occurred_at, lot_id FROM loyalty_entry WHERE org_id = {orgId} AND customer_id = {customerId}",
            r => new PointsLine(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.Time(3), r.Maybe<Guid>(4)),
            ct
        );
        return account with { Credit = credit, Points = points };
    }
}
