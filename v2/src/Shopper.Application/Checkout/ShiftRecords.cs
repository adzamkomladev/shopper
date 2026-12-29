using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Application.Ledger;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Domain.Ledger;
using Shopper.Domain.Shifts;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

/// <summary>Everything one close writes: the Z, its tenders and movements, one balanced entry, and the audit row.</summary>
internal static class ShiftRecords
{
    /// <summary>Whether this register already closed that shift, so asking again after a lost answer finds it.</summary>
    public static Task<bool> IsClosedAsync(CommandScope scope, Cashier cashier, Guid shiftId, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"SELECT true FROM shift WHERE org_id = {scope.OrgId} AND id = {shiftId} AND device_id = {cashier.Register.DeviceId}",
            r => r.GetBoolean(0),
            ct
        );

    public static async Task CloseAsync(
        CommandScope scope,
        Cashier cashier,
        BrowserShift shift,
        ShiftTotals totals,
        DrawerCount declared,
        ShiftComparison judged,
        Guid? approver,
        string appVersion,
        CancellationToken ct
    )
    {
        var (register, now) = (cashier.Register, IsoTime.Truncate(DateTimeOffset.UtcNow));
        var name = await scope.Db.FirstAsync(
            $"SELECT name FROM device WHERE org_id = {scope.OrgId} AND id = {register.DeviceId}",
            r => r.GetString(0),
            ct
        );
        var cashiers = await scope.Db.QueryAsync(
            $"""
            SELECT u.id, u.name FROM "user" u WHERE u.org_id = {scope.OrgId} AND (u.id = {shift.OpenedBy} OR u.id IN (
              SELECT s.cashier_id FROM browser_shift_event e JOIN sale s ON s.org_id = e.org_id AND s.id = e.event_id
              WHERE e.org_id = {scope.OrgId} AND e.shift_id = {shift.Id} AND e.kind = {ShiftBook.Sale}))
            ORDER BY u.name, u.id
            """,
            r => new ShiftCashier(r.GetGuid(0), r.GetString(1)),
            ct
        );
        var anchor = await scope.Db.FirstAsync(
            $"SELECT chain_seq, hash FROM audit_log WHERE org_id = {scope.OrgId} AND chain_seq IS NOT NULL ORDER BY chain_seq DESC LIMIT 1",
            r => new ShiftAnchor(r.GetInt64(0), r.GetString(1)),
            ct
        );
        var report = new ZReport(
            "z",
            shift.Id,
            register.StoreId,
            register.BranchId,
            register.DeviceId,
            name,
            shift.OpenedAt,
            shift.OpenedBy,
            now,
            totals.Sales,
            totals.Refunds,
            totals.Tenders,
            totals.Cash,
            await ShiftBook.MovementsAsync(scope.Db, scope.OrgId, shift.Id, ct),
            cashiers,
            appVersion,
            declared,
            judged.Variances,
            judged.Threshold,
            approver,
            now,
            cashier.UserId,
            anchor ?? new ShiftAnchor(0, AuditEntry.Genesis),
            totals.Account
        );
        report.Check();
        await WriteAsync(scope, cashier, report, ct);
        await PostAsync(scope, report, ct);
        await scope.Db.ExecuteAsync(
            $"UPDATE browser_shift SET status = 'closed', updated_at = now() WHERE org_id = {scope.OrgId} AND id = {shift.Id}",
            ct
        );
        var audit = new JsonObject
        {
            ["expectedCash"] = totals.Cash.Expected,
            ["variances"] = new JsonArray([
                .. judged.Variances.Select(v => new JsonObject { ["tender"] = v.Tender, ["variance"] = v.Variance }),
            ]),
            ["anchor"] = new JsonObject { ["seq"] = report.Anchor.Seq, ["hash"] = report.Anchor.Hash },
        };
        await scope.AuditAsync("shift.close", ShiftBook.About(shift.Id, audit), ct);
    }

    private static async Task WriteAsync(CommandScope scope, Cashier cashier, ZReport z, CancellationToken ct)
    {
        var (db, orgId) = (scope.Db, scope.OrgId);
        var document = JsonSerializer.SerializeToNode(z, DomainJson.Default.ZReport)!;
        var hash = CanonicalJson.Hash(
            new JsonObject
            {
                ["orgId"] = orgId.ToString(),
                ["sessionId"] = cashier.SessionId.ToString(),
                ["report"] = document.DeepClone(),
            }
        );
        // The stored shape is v1's shift.closed event, version 2.
        await db.ExecuteAsync(
            $"""
            INSERT INTO shift (id, org_id, device_id, store_id, branch_id, opened_at, opened_by, closed_at, closed_by, session_id,
              approver_id, float, variance_threshold, expected_cash, declared_cash, report, anchor_seq, anchor_hash,
              event_version, content_hash)
            VALUES ({z.ShiftId}, {orgId}, {z.DeviceId}, {z.StoreId}, {z.BranchId}, {z.OpenedAt}, {z.OpenedBy}, {z.ClosedAt},
              {z.ClosedBy}, {cashier.SessionId}, {z.ApproverId}, {z.Cash.Float}, {z.Threshold}, {z.Cash.Expected},
              {z.Declared.Cash}, {document}, {z.Anchor.Seq}, {z.Anchor.Hash}, 2, {hash})
            """,
            ct
        );
        foreach (var (tender, variance) in z.Tenders.Zip(z.Variances))
            await db.ExecuteAsync(
                $"""
                INSERT INTO shift_tender (org_id, shift_id, tender, sales, refunds, expected, declared, variance)
                VALUES ({orgId}, {z.ShiftId}, {tender.Tender}, {tender.Sales}, {tender.Refunds}, {tender.Expected},
                  {variance.Declared}, {variance.Variance})
                """,
                ct
            );
        await db.ExecuteAsync(
            $"""
            INSERT INTO shift_movement (id, org_id, shift_id, kind, amount, reason, actor_id, at)
            SELECT id, org_id, shift_id, kind, amount, reason, actor_id, at FROM browser_shift_movement
            WHERE org_id = {orgId} AND shift_id = {z.ShiftId}
            """,
            ct
        );
    }

    /// <summary>Drops move to the safe, and what the count found over or short leaves each account agreeing with it.</summary>
    private static Task PostAsync(CommandScope scope, ZReport z, CancellationToken ct) =>
        Journal.PostAsync(
            scope,
            new JournalEntry("shift", z.ShiftId, z.ClosedAt, z.BranchId, $"Shift close {z.RegisterName}".Trim()),
            ShiftPostings.Of(z),
            ct
        );
}
