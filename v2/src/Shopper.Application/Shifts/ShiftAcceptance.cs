using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Application.Access;
using Shopper.Application.Ledger;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Audit;
using Shopper.Domain.Ledger;
using Shopper.Domain.Shifts;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Shifts;

/// <summary>Records a till's closed shift once: its Z, a row for each way of paying, its cash movements and its journal entry.</summary>
public sealed class ShiftAcceptance(CommandRunner commands)
{
    public Task<AcceptedShift> AcceptAsync(RegisterScope register, ShiftUpload upload, string version, CancellationToken ct)
    {
        var closed = ShiftClosedEvent.Decode(upload.Shift);
        var report = closed.Shift.Report;
        var hash = CanonicalJson.Hash(JsonSerializer.SerializeToNode(closed.Shift, DomainJson.Default.ClosedShiftSnapshot));
        var now = IsoTime.Truncate(DateTimeOffset.UtcNow);
        // A till's clock may run a little ahead. Nothing is judged or posted in the future.
        var at = report.ClosedAt < now ? report.ClosedAt : now;
        return commands.RunAsync(
            "shift.accept",
            register.Context(version) with
            {
                DeviceTime = report.ClosedAt,
            },
            async scope =>
            {
                await AuthorizeAsync(scope, register, closed.Shift, upload.Proof, at, ct);
                var result = new AcceptedShift(report.ShiftId, report.ClosedAt);
                var saved = await scope.Db.FirstAsync(
                    $"SELECT content_hash FROM shift WHERE org_id = {scope.OrgId} AND id = {report.ShiftId}",
                    r => r.GetString(0),
                    ct
                );
                if (saved is not null)
                    return saved == hash
                        ? new Outcome<AcceptedShift>(result, null)
                        : throw new RuleException("CONFLICT", "This shift was already recorded with different details.");

                await RequireGrantsAsync(scope, register, report, at, ct);
                report.Check();
                await SaveAsync(scope, closed, hash, ct);
                await Journal.PostAsync(
                    scope,
                    new JournalEntry("shift", report.ShiftId, at, register.BranchId, $"Shift close {report.RegisterName}".Trim()),
                    ShiftPostings.Of(report),
                    ct
                );
                return new Outcome<AcceptedShift>(result, About(report));
            },
            ct
        );
    }

    private static async Task AuthorizeAsync(
        CommandScope scope,
        RegisterScope register,
        ClosedShiftSnapshot shift,
        string proof,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        var report = shift.Report;
        if (
            (shift.OrgId, report.StoreId, report.BranchId, report.DeviceId)
            != (register.OrgId, register.StoreId, register.BranchId, register.DeviceId)
        )
            throw new RuleException("SCOPE", "This shift belongs to another register.");
        var session = await CashierSessions.RequireAsync(
            scope,
            register,
            (shift.OrgId, shift.SessionId),
            proof,
            Permissions.OpenShift,
            at,
            ct
        );
        if (session.UserId != report.ClosedBy)
            throw new RuleException("INVALID_SESSION", "This shift does not match the sign-in that closed it.");
    }

    private static async Task RequireGrantsAsync(
        CommandScope scope,
        RegisterScope register,
        ZReport report,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        Task<bool> HoldsAsync(Guid user, string permission, bool tillOnly) =>
            Grants.HoldsAsync(scope.Db, scope.OrgId, user, permission, register.BranchId, at, ct, tillOnly);
        if (!await HoldsAsync(report.ClosedBy, Permissions.OpenShift, tillOnly: true))
            throw new RuleException("FORBIDDEN", "This cashier may not close a shift on this till.");
        if (report.ApproverId is not { } manager)
            return;
        if (!await HoldsAsync(manager, Permissions.ApproveShift, tillOnly: false))
            throw new RuleException("INVALID_SESSION", "The difference was not approved by someone who may do it.");
        scope.Context = scope.Context with { ApproverId = manager };
    }

    private static async Task SaveAsync(CommandScope scope, ShiftClosedEvent closed, string hash, CancellationToken ct)
    {
        var report = closed.Shift.Report;
        var document = JsonSerializer.SerializeToNode(report, DomainJson.Default.ZReport)!.AsObject();
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO shift (id, org_id, device_id, store_id, branch_id, opened_at, opened_by, closed_at, closed_by, session_id,
              approver_id, float, variance_threshold, expected_cash, declared_cash, report, anchor_seq, anchor_hash,
              event_version, content_hash)
            VALUES ({report.ShiftId}, {scope.OrgId}, {report.DeviceId}, {report.StoreId}, {report.BranchId}, {report.OpenedAt},
              {report.OpenedBy}, {report.ClosedAt}, {report.ClosedBy}, {closed.Shift.SessionId}, {report.ApproverId},
              {report.Cash.Float}, {report.Threshold}, {report.Cash.Expected}, {report.Declared.Cash}, {document},
              {report.Anchor.Seq}, {report.Anchor.Hash}, {(long)closed.V}, {hash})
            """,
            ct
        );
        foreach (var (i, tender) in report.Tenders.Index())
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO shift_tender (org_id, shift_id, tender, sales, refunds, expected, declared, variance)
                VALUES ({scope.OrgId}, {report.ShiftId}, {tender.Tender}, {tender.Sales}, {tender.Refunds}, {tender.Expected},
                  {report.Variances[i].Declared}, {report.Variances[i].Variance})
                """,
                ct
            );
        foreach (var movement in report.Movements)
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO shift_movement (org_id, shift_id, kind, amount, reason, actor_id, at)
                VALUES ({scope.OrgId}, {report.ShiftId}, {movement.Kind}, {movement.Amount}, {movement.Reason},
                  {movement.ActorId}, {movement.At})
                """,
                ct
            );
    }

    private static AuditDetails About(ZReport report) =>
        new(
            new JsonObject
            {
                ["id"] = report.ShiftId.ToString(),
                ["closedAt"] = IsoTime.Format(report.ClosedAt),
                ["expectedCash"] = report.Cash.Expected,
                ["variances"] = JsonSerializer.SerializeToNode(report.Variances, DomainJson.Default.ListTenderVariance),
                ["anchor"] = JsonSerializer.SerializeToNode(report.Anchor, DomainJson.Default.ShiftAnchor),
            }
        )
        {
            Entity = "shift",
            EntityId = report.ShiftId,
        };
}
