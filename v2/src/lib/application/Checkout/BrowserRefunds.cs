using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Refunds;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

/// <param name="Id">Chosen by the page, so a form sent twice refunds once.</param>
/// <param name="CardReference">From the card machine's refund slip.</param>
/// <param name="ManagerId">Who typed their PIN to allow it, when the cashier may not.</param>
public sealed record RefundOrder(
    Guid Id,
    Guid SaleId,
    IReadOnlyList<ReturnedLine> Lines,
    string Method,
    string Reason,
    string? CardReference = null,
    Guid? ManagerId = null,
    string? Pin = null,
    Guid? ApprovalId = null
);

/// <summary>Takes goods back on a browser register, with the till's own refund rules and event.</summary>
public sealed class BrowserRefunds(CommandRunner commands, NpgsqlDataSource source, string appVersion)
{
    // shortcut: every browser register asks for a manager after 30 days, v1's default. A shop with its own window keeps
    // it on each till; move it to the shop's settings when one asks for the same in the browser.
    public static readonly RefundPolicy Policy = new();

    public async Task<Guid> RefundAsync(Cashier cashier, RefundOrder order, CancellationToken ct)
    {
        var approver = order.ApprovalId is null ? await ApproverAsync(cashier, order, ct) : null;
        return await commands.RunAsync(
            "refund.accept",
            cashier.Context(appVersion) with
            {
                Reason = order.Reason.Trim(),
            },
            async scope =>
            {
                var made = await scope.Db.FirstAsync(
                    $"""
                    SELECT true FROM refund WHERE org_id = {scope.OrgId} AND id = {order.Id}
                      AND original_sale_id = {order.SaleId} AND device_id = {cashier.Register.DeviceId}
                      AND cashier_id = {cashier.UserId}
                    """,
                    r => r.GetBoolean(0),
                    ct
                );
                if (made)
                    return new Outcome<Guid>(order.Id, null);
                var sold = await RequireAsync(scope.Db, cashier, order.SaleId, ct);
                if (approver is null && order.ApprovalId is null && Policy.NeedsManager(sold, DateTimeOffset.UtcNow))
                    throw new RuleException("APPROVAL_REQUIRED", "This sale is over 30 days old. A manager has to approve it.");
                var shift = await ShiftBook.RequireAsync(scope, cashier, ct);
                var number = await BrowserReceipts.NextAsync(scope, cashier.Register.DeviceId, ct);
                var refund = await BuildAsync(scope.Db, cashier, sold, order, approver, number, ct);
                if (order.ApprovalId is { } id)
                {
                    var answer = (await ApprovalInbox.ReadAsync(scope.Db, scope.Context, id, ct)).Single();
                    refund = answer.Authorize(refund);
                }
                var recorded = await RefundAcceptance.AcceptAsync(scope, cashier.Register, refund, cashier.Proof, ct);
                await ShiftBook.LinkAsync(scope, shift, ShiftBook.Refund, order.Id, ct);
                return new Outcome<Guid>(order.Id, recorded.Audit);
            },
            ct
        );
    }

    /// <summary>What the refund would pay back. Nothing is written, and it is worked out again when it is made.</summary>
    public async Task<RefundSnapshot> PreviewAsync(Cashier cashier, SoldSale sold, RefundOrder order, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var unfinished = order with { Reason = "preview", CardReference = "preview" };
        return (await BuildAsync(db, cashier, sold, unfinished, null, null, ct)).Refund;
    }

    /// <summary>The people who may allow a refund here, by PIN.</summary>
    public static Task<List<Manager>> ManagersAsync(NpgsqlConnection db, Cashier cashier, CancellationToken ct) =>
        ManagerPins.ListAsync(db, cashier, Permissions.ApproveRefund, ct);

    private static async Task<SoldSale> RequireAsync(NpgsqlConnection db, Cashier cashier, Guid saleId, CancellationToken ct) =>
        await RefundLookup.ByIdAsync(db, cashier.OrgId, cashier.Register.StoreId, saleId, ct)
        ?? throw new RuleException("NOT_FOUND", "This store has no such sale.");

    private async Task<RefundEvent> BuildAsync(
        NpgsqlConnection db,
        Cashier cashier,
        SoldSale sold,
        RefundOrder order,
        Guid? approver,
        string? number,
        CancellationToken ct
    )
    {
        var rounding = await db.FirstAsync($"SELECT cash_rounding FROM org WHERE id = {cashier.OrgId}", r => r.GetString(0), ct);
        var register = cashier.Register;
        var stamp = new RefundStamp(
            order.Id,
            cashier.OrgId,
            register.DeviceId,
            register.StoreId,
            register.BranchId,
            cashier.UserId,
            cashier.SessionId,
            appVersion,
            IsoTime.Truncate(DateTimeOffset.UtcNow),
            0,
            number
        );
        var reference = order.Method switch
        {
            TenderKinds.Card => order.CardReference?.Trim() ?? "",
            // Back to the wallet that paid. Without one there is nobody to send it to.
            TenderKinds.Momo => sold.Sale.Tenders.FirstOrDefault(t => t.Kind == TenderKinds.Momo)?.Reference
                ?? throw new RuleException("TENDER_INVALID", "This sale was not paid by MoMo. Refund it another way."),
            _ => null,
        };
        var tender = new RefundTender(order.Method, reference);
        sold.RequireWholeItems(order.Lines);
        return RefundBuilder.Build(sold, order.Lines, tender, order.Reason, approver, stamp, rounding!);
    }

    /// <summary>Who allows it: the cashier when they may, or the manager who typed their PIN.</summary>
    private async Task<Guid?> ApproverAsync(Cashier cashier, RefundOrder order, CancellationToken ct)
    {
        if (order.ManagerId is not { } managerId)
        {
            await using var db = await source.OpenConnectionAsync(ct);
            var (branch, now) = (cashier.Register.BranchId, DateTimeOffset.UtcNow);
            var own = await Grants.HoldsAsync(db, cashier.OrgId, cashier.UserId, Permissions.ApproveRefund, branch, now, ct);
            return own ? cashier.UserId : null;
        }
        var audit = new JsonObject { ["saleId"] = order.SaleId.ToString() };
        await ManagerPins.RequireAsync(
            commands,
            source,
            "refund.approve",
            cashier.Context(appVersion),
            (managerId, order.Pin),
            new AuditDetails(audit) { Entity = "refund", EntityId = order.Id },
            ct
        );
        return managerId;
    }
}
