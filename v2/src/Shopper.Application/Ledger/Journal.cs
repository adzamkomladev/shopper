using Shopper.Domain;
using Shopper.Domain.Ledger;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Ledger;

public sealed record JournalEntry(
    string Source,
    Guid SourceId,
    DateTimeOffset OccurredAt,
    Guid? BranchId,
    string Memo,
    Guid? ReversesId = null
);

/// <summary>The only writer of journal rows. An entry is posted with the change that caused it, and once per source.</summary>
public static class Journal
{
    public static async Task PostAsync(CommandScope scope, JournalEntry entry, IReadOnlyList<Posting> lines, CancellationToken ct)
    {
        var balanced = SalePostings.Balanced(lines);
        if (balanced.Count == 0)
            return;
        var day = await PostingDayAsync(scope, entry.OccurredAt, ct);
        var id = await scope.Db.FirstAsync(
            $"""
            INSERT INTO journal_entry (org_id, posted_on, occurred_at, source, source_id, branch_id, memo, actor_id, reverses_id)
            VALUES ({scope.OrgId}, {day}, {entry.OccurredAt}, {entry.Source}, {entry.SourceId}, {entry.BranchId}, {entry.Memo},
              {scope.Context.ActorId}, {entry.ReversesId})
            ON CONFLICT (org_id, source, source_id) DO NOTHING RETURNING id
            """,
            r => (Guid?)r.GetGuid(0),
            ct
        );
        if (id is null)
            return;
        var accounts = balanced.Select(l => l.Account).ToArray();
        var amounts = balanced.Select(l => l.Amount).ToArray();
        var written = await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO journal_line (org_id, entry_id, account_id, amount, posted_on, branch_id)
            SELECT {scope.OrgId}, {id}, a.id, l.amount, {day}, {entry.BranchId}
            FROM unnest({accounts}, {amounts}) WITH ORDINALITY AS l(key, amount, position)
            JOIN ledger_account a ON a.org_id = {scope.OrgId} AND a.system_key = l.key
            ORDER BY l.position
            """,
            ct
        );
        if (written != balanced.Count)
            throw new InvalidOperationException("A ledger account is missing, so the entry would not balance.");
    }

    /// <summary>The entry's own day, or the day after the books were locked.</summary>
    private static async Task<DateOnly> PostingDayAsync(CommandScope scope, DateTimeOffset at, CancellationToken ct)
    {
        var day = Accra.Day(at);
        var locked = await scope.Db.FirstAsync(
            $"SELECT ledger_locked_through FROM org WHERE id = {scope.OrgId}",
            r => r.Maybe<DateOnly>(0),
            ct
        );
        return locked >= day ? locked.Value.AddDays(1) : day;
    }
}
