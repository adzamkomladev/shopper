using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Audit;
using Shopper.Domain.Shifts;

namespace Shopper.Desktop.Selling;

/// <summary>What a counted shift still needs before it closes.</summary>
/// <param name="Variances">Null for somebody who may not read reports: they are told only whether a manager has to come.</param>
public sealed record ShiftDecision(bool NeedsManager, long Threshold, List<TenderVariance>? Variances);

/// <summary>The end of a shift: count without being told what to find, have a large difference approved, then the Z.</summary>
public sealed partial class Shifts
{
    /// <summary>Final. Nothing is taken or paid out from here until the shift closes and another opens.</summary>
    public Task CountAsync(Cashier cashier, DrawerCount count)
    {
        var (device, server) = clock.Read();
        cashier.Require(Permissions.OpenShift, server);
        return commands.RunAsync("shift.declare", cashier.Actor(device), db =>
        {
            var shift = RequireOpen(db);
            if (HasPaidBasket(db))
                throw new RuleException(
                    "SHIFT_BUSY",
                    "A sale has a payment on it already. Finish it or take the payment off, then count."
                );
            // The limit is fixed now, so a later change of the settings cannot judge this count differently.
            var limit = RegisterSettings.Read(db, register).VarianceThreshold;
            var kept = new StoredCount(count.Counts, count.Cash, count.Card, count.Momo, limit);
            db.Execute(
                $"""
                UPDATE shift SET status = 'declared', declaration = {JsonSerializer.Serialize(
                    kept,
                    DomainJson.Default.StoredCount
                )}
                WHERE id = {shift.Id}
                """
            );
            var judged = Read(db, shift).Totals.Compare(count.Cash, count.Card, count.Momo, limit);
            var payload = new JsonObject
            {
                ["shiftId"] = shift.Id.ToString(),
                ["declared"] = JsonSerializer.SerializeToNode(count, DomainJson.Default.DrawerCount),
                ["variances"] = JsonSerializer.SerializeToNode(judged.Variances, DomainJson.Default.ListTenderVariance),
                ["approvalRequired"] = judged.ApprovalRequired,
            };
            return (0, new LocalAudit(payload, "shift", shift.Id));
        });
    }

    /// <summary>How the count compares, read again after a restart.</summary>
    public Task<ShiftDecision> CountedAsync(Cashier cashier)
    {
        cashier.Require(Permissions.OpenShift, clock.Read().Server);
        return store.ReadAsync(db =>
        {
            var shift = RequireCounted(db);
            var judged = Judge(Count(db, shift), Read(db, shift).Totals);
            return new ShiftDecision(
                judged.ApprovalRequired,
                judged.Threshold,
                cashier.May(Permissions.ReadReports) ? judged.Variances : null
            );
        });
    }

    /// <param name="managerId">Who typed <paramref name="pin"/>, when the difference is over the limit.</param>
    public async Task<ZReport> CloseAsync(Cashier cashier, Guid? managerId = null, string? pin = null)
    {
        if ((await CountedAsync(cashier)).NeedsManager && managerId is null)
            throw new RuleException("APPROVAL_REQUIRED", "A manager has to approve this difference with their PIN.");
        Guid? approver = managerId is { } manager
            ? await approvals.ApproveAsync(cashier, manager, pin ?? "", Permissions.ApproveShift)
            : null;
        var (device, server) = clock.Read();
        var at = IsoTime.Truncate(cashier.Require(Permissions.OpenShift, server));
        return await commands.RunAsync("shift.close", cashier.Actor(device), db =>
        {
            var shift = RequireCounted(db);
            var report = Report(db, shift, cashier, approver, at);
            // The till never closes on figures the box would send back.
            report.Check();
            HostSessions.Keep(db, register, cashier.Session);
            db.Execute(
                $"""
                UPDATE shift SET status = 'closed', closed_at = {at}, closed_by = {cashier.UserId},
                  closed_session_id = {cashier.Session.Id}, approver_id = {approver},
                  report = {JsonSerializer.Serialize(report, DomainJson.Default.ZReport)},
                  anchor_seq = {report.Anchor.Seq}, anchor_hash = {report.Anchor.Hash} WHERE id = {shift.Id}
                """
            );
            var payload = new JsonObject
            {
                ["shiftId"] = shift.Id.ToString(),
                ["expectedCash"] = report.Cash.Expected,
                ["variances"] = JsonSerializer.SerializeToNode(report.Variances, DomainJson.Default.ListTenderVariance),
                ["anchor"] = JsonSerializer.SerializeToNode(report.Anchor, DomainJson.Default.ShiftAnchor),
            };
            return (report, new LocalAudit(payload, "shift", shift.Id, approver));
        });
    }

    private ZReport Report(SqliteConnection db, Shift shift, Cashier cashier, Guid? approver, DateTimeOffset at)
    {
        var (totals, movements, people) = Read(db, shift);
        var count = Count(db, shift);
        var opener = db.First($"SELECT opened_by FROM shift WHERE id = {shift.Id}", r => r.Id(0));
        var names = db.Query($"SELECT user_id, name FROM till_staff WHERE org_id = {register.OrgId}", r =>
                (r.Id(0), r.GetString(1))
            )
            .ToDictionary();
        var anchor = db.First(
            $"SELECT chain_seq, hash FROM till_audit WHERE org_id = {register.OrgId} ORDER BY chain_seq DESC LIMIT 1",
            r => new ShiftAnchor(r.GetInt64(0), r.GetString(1))
        );
        return new ZReport(
            ZReport.Closed,
            shift.Id,
            register.StoreId,
            register.BranchId,
            register.DeviceId,
            RegisterSettings.Read(db, register).RegisterName,
            shift.OpenedAt,
            opener,
            at,
            totals.Sales,
            totals.Refunds,
            totals.Tenders,
            totals.Cash,
            movements,
            [.. people.Prepend(opener).Distinct().Select(id => new ShiftCashier(id, names.GetValueOrDefault(id)))],
            appVersion,
            count.Count,
            Judge(count, totals).Variances,
            count.Threshold,
            approver,
            at,
            cashier.UserId,
            anchor ?? new ShiftAnchor(0, AuditEntry.Genesis),
            totals.Account
        );
    }

    private static ShiftComparison Judge(StoredCount count, ShiftTotals totals) =>
        totals.Compare(count.Cash, count.Card, count.Momo, count.Threshold);

    private static StoredCount Count(SqliteConnection db, Shift shift) =>
        db.First($"SELECT declaration FROM shift WHERE id = {shift.Id}", r =>
            JsonSerializer.Deserialize(r.GetString(0), DomainJson.Default.StoredCount)
        )!;

    private Shift RequireCounted(SqliteConnection db) =>
        Find(db) switch
        {
            { Status: "declared" } shift => shift,
            null => throw new RuleException("SHIFT_REQUIRED", "This till has no open shift."),
            _ => throw new RuleException("SHIFT_OPEN", "Count the drawer first."),
        };

    /// <summary>Money on an unfinished sale is in the drawer already, but in no report until that sale completes.</summary>
    private bool HasPaidBasket(SqliteConnection db) =>
        db.First(
            $"""
            SELECT EXISTS (SELECT 1 FROM sale_draft_tender t JOIN sale_draft d ON d.id = t.draft_id
              WHERE d.org_id = {register.OrgId} AND d.device_id = {register.DeviceId} AND d.status IN ('open', 'held')
                AND t.status NOT IN ('failed', 'expired'))
            """,
            r => r.GetBoolean(0)
        );
}
