using System.Text.Json.Nodes;
using Shopper.Application.Access;
using Shopper.Application.Payments;
using Shopper.Application.Registers;
using Shopper.Application.Sales;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Refunds;

/// <summary>
/// The one way a refund enters the books. Like a sale, it may be sent any number of times: the first is recorded and
/// every other answers with what was recorded.
/// </summary>
public sealed class RefundAcceptance(CommandRunner commands)
{
    public Task<AcceptedRefund> AcceptAsync(RegisterScope register, RefundEvent recorded, string proof, CancellationToken ct)
    {
        var refund = recorded.Refund;
        var context = register.Context(refund.AppVersion) with
        {
            ActorId = refund.CashierId,
            DeviceTime = refund.DeviceTime,
            Reason = refund.Reason,
        };
        return commands.RunAsync("refund.accept", context, scope => AcceptAsync(scope, register, recorded, proof, ct), ct);
    }

    /// <summary>For a command that already holds the shop's lock, such as a refund made in the browser.</summary>
    internal static async Task<Outcome<AcceptedRefund>> AcceptAsync(
        CommandScope scope,
        RegisterScope register,
        RefundEvent recorded,
        string proof,
        CancellationToken ct
    )
    {
        var refund = recorded.Refund;
        var hash = RefundEvents.ContentHash(refund);
        var saved = await scope.Db.FirstAsync(
            $"SELECT content_hash, occurred_at, total FROM refund WHERE org_id = {scope.OrgId} AND id = {refund.Id}",
            r => new { Hash = r.GetString(0), Answer = new AcceptedRefund(refund.Id, r.Time(1), r.GetInt64(2)) },
            ct
        );
        var now = DateTimeOffset.UtcNow;
        var at = saved?.Answer.OccurredAt ?? IsoTime.Truncate(refund.At < now ? refund.At : now);
        await AuthorizeAsync(scope, register, refund, proof, at, ct);
        if (saved is not null)
            return saved.Hash == hash
                ? new Outcome<AcceptedRefund>(saved.Answer, null)
                : throw new RuleException("CONFLICT", "A different refund was already recorded under this identity.");

        // Locked until the refund commits, so two registers cannot both return the last one.
        await scope.Db.ExecuteAsync(
            $"SELECT 1 FROM sale WHERE org_id = {scope.OrgId} AND id = {refund.OriginalSaleId} FOR UPDATE",
            ct
        );
        var sold = await RefundLookup.ByIdAsync(scope.Db, scope.OrgId, register.StoreId, refund.OriginalSaleId, ct)
            ?? throw new RuleException("INVALID_REFERENCE", "The sale being refunded is not one of this store's.");
        var overflow = refund.CreditNoteNumber?.Contains("-X", StringComparison.Ordinal) ?? false;
        await SaleTenders.CheckReceiptAsync(scope, refund.DeviceId, refund.CreditNoteNumber, overflow, ct);
        RefundChecks.Lines(refund, sold);
        RefundChecks.Payout(refund, await RoundingAsync(scope, ct));
        var moves = await RefundAccounts.ReadAsync(scope, sold.Sale, ct);
        var share = RefundChecks.Split(refund, moves.State);
        var fiscalDocId = await RefundRecords.WriteAsync(scope, recorded, sold, share, moves, hash, at, ct);
        if (refund.Tender.Kind == TenderKinds.Momo)
            await MomoRefunds.SendAsync(scope, refund, ct);
        scope.Announce(refund.StoreId, Topics.Sales, 0);
        return new Outcome<AcceptedRefund>(
            new AcceptedRefund(refund.Id, at, refund.Total),
            new AuditDetails(Audit(refund, share, at, fiscalDocId)) { Entity = "refund", EntityId = refund.Id }
        );
    }

    /// <summary>A cashier who may return goods, and the named manager's power to approve it if there is one.</summary>
    private static async Task AuthorizeAsync(
        CommandScope scope,
        RegisterScope register,
        RefundSnapshot refund,
        string proof,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        var here = (refund.OrgId, refund.DeviceId, refund.BranchId, refund.StoreId);
        if (here != (register.OrgId, register.DeviceId, register.BranchId, register.StoreId))
            throw new RuleException("SCOPE", "This refund belongs to another register.");
        // shortcut: v1's remote approval is not in v2 yet; such a refund stays on its till, unsent.
        if (refund.ApprovalId is not null)
            throw new RuleException("NOT_SUPPORTED_YET", "Remotely approved refunds cannot be uploaded to this version yet.");
        var claimed = (refund.OrgId, refund.SessionId);
        var session = await CashierSessions.RequireAsync(scope, register, claimed, proof, Permissions.RequestRefund, at, ct);
        if (session.UserId != refund.CashierId)
            throw new RuleException("INVALID_SESSION", "The refund names another cashier than the one signed in.");
        if (refund.ApproverId is not { } manager)
            return;
        if (!await Grants.HoldsAsync(scope.Db, scope.OrgId, manager, Permissions.ApproveRefund, refund.BranchId, at, ct))
            throw new RuleException("INVALID_SESSION", "The refund was not approved by someone who may do it.");
        scope.Context = scope.Context with { ApproverId = manager };
    }

    private static async Task<string> RoundingAsync(CommandScope scope, CancellationToken ct) =>
        await scope.Db.FirstAsync($"SELECT cash_rounding FROM org WHERE id = {scope.OrgId}", r => r.GetString(0), ct)
        ?? Settlement.RoundToTenPesewas;

    /// <summary>The excess is for review: what two offline registers both credited, and the shop kept.</summary>
    private static JsonObject Audit(RefundSnapshot refund, RefundShare share, DateTimeOffset at, Guid? fiscalDocId) =>
        new()
        {
            ["id"] = refund.Id.ToString(),
            ["occurredAt"] = IsoTime.Format(at),
            ["total"] = refund.Total,
            ["fiscalDocId"] = fiscalDocId?.ToString(),
            ["excess"] = new JsonObject
            {
                ["account"] = Money.Subtract(refund.AccountCredit, share.Account),
                ["points"] = refund.PointsReturned - share.Points,
            },
            ["originalSaleId"] = refund.OriginalSaleId.ToString(),
            ["tender"] = refund.Tender.Kind,
            ["lines"] = new JsonArray([
                .. refund.Lines.Select(l => new JsonObject
                {
                    ["originalLineId"] = l.OriginalLineId.ToString(),
                    ["quantityThousandths"] = l.Tax.QuantityThousandths,
                }),
            ]),
        };
}
