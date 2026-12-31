using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;
using Shopper.Domain.Refunds;

namespace Shopper.Desktop.Returns;

public sealed partial class ReturnDesk
{
    /// <returns>The refund's receipt, which for a VAT invoice is its credit note.</returns>
    public async Task<ReceiptDocument> RefundAsync(
        Cashier cashier,
        FoundSale found,
        ReturnOrder order,
        CancellationToken ct = default
    )
    {
        cashier.Require(Permissions.RequestRefund, clock.Read().Server);
        await store.ReadAsync(shifts.RequireOpen);
        // Judged again: the sale may have grown too old, or the shop's rules changed, while it was on the screen.
        found = await JudgeAsync(found.Sold, found.Here, found.Seen);
        if (found.Unanswered is not null)
            throw new RuleException("REFUND_UNANSWERED", "An earlier return of this sale is not finished. Finish it first.");
        if (order.ManagerId is null && order.ApprovalId is null && found.NeedsManager)
            throw new RuleException("APPROVAL_REQUIRED", "A manager has to approve this return.");
        // Priced first: a manager should not type their PIN for a return that cannot be made.
        var rounding = await store.ReadAsync(db => catalogue.References(db).Settings.CashRounding);
        var preview = Build(cashier, found, order, null, null, rounding);
        var remote = order.ApprovalId is { } id ? await client.ApprovalAsync(id, cashier.Session.Token, ct) : null;
        if (remote is not null)
            remote.Authorize(preview);
        Guid? approver =
            remote is null && order.ManagerId is { } manager
                ? await approvals.ApproveAsync(cashier, manager, order.Pin ?? "", Permissions.ApproveRefund)
                : null;
        // A sale the server has never seen cannot have come back anywhere else.
        return found.Here && !await store.ReadAsync(db => PastSales.Sent(db, register, found.Sold.Sale.Id))
            ? await RecordAsync(cashier, found, Make, null)
            : await AskAsync(cashier, found, await ReserveAsync(cashier, Make), allowOffline: found.Here, ct);

        RefundEvent Make(SqliteConnection db)
        {
            if (found.Here && PastSales.RefundsOf(db, register, found.Sold.Sale.Id).Count != found.Seen)
                throw new RuleException("SALE_CHANGED", "Something of this sale came back since. Open it again.");
            var refund = Build(cashier, found, order, approver, ReceiptNumbers.Take(db, register).Number, rounding);
            if (remote is null)
                return refund;
            if (
                db.First(
                    $"SELECT 1 FROM refund WHERE org_id={register.OrgId} AND json_extract(payload,'$.refund.approvalId')={remote.Id}",
                    _ => true
                )
            )
                throw new RuleException("APPROVAL", "That approval has already been used.");
            return remote.Authorize(refund);
        }
    }

    private Task<ReceiptDocument> RecordAsync(
        Cashier cashier,
        FoundSale found,
        Func<SqliteConnection, RefundEvent> make,
        DateTimeOffset? accepted
    ) => commands.RunAsync("refund.record", cashier.Actor(clock.Read().Device), db =>
        {
            var shift = shifts.RequireOpen(db);
            var made = make(db);
            var refund = made.Refund;
            // Asked again while the first answer was still on its way: both say yes, and it is one return.
            if (PastSales.Receipt(db, register, refund.Id) is { } done)
                return (done, new LocalAudit(new JsonObject { ["again"] = refund.Id.ToString() }, "refund", refund.Id));
            var original = found.Sold.Sale;
            var names = SaleRows.Names(db, register, cashier, catalogue.References(db).Settings.Tin);
            var receipt = ReceiptBuilder.Build(refund, original.ReceiptNumber, original.Customer, names);
            Guid? saleId = found.Here ? original.Id : null;
            var sold = found.Here ? null : JsonSerializer.Serialize(found.Sold, ContractsJson.Default.SoldSale);
            Forget(db, refund.Id);
            db.Execute(
                $"""
                INSERT INTO refund (id, org_id, device_id, original_sale_id, origin, original, payload, receipt, session_id,
                  shift_id, created_at, accepted_at)
                VALUES ({refund.Id}, {register.OrgId}, {register.DeviceId}, {original.Id}, {(found.Here ? "local" : "server")},
                  {sold}, {JsonSerializer.Serialize(made, DomainJson.Default.RefundEvent)},
                  {JsonSerializer.Serialize(receipt, DomainJson.Default.ReceiptDocument)}, {refund.SessionId}, {shift.Id},
                  {refund.At}, {accepted})
                """
            );
            foreach (var line in refund.Lines)
                db.Execute(
                    $"""
                    INSERT INTO stock_movement (id, org_id, device_id, branch_id, product_id, sale_id, sale_line_id, refund_id,
                      refund_line_id, quantity_thousandths, reason, occurred_at)
                    VALUES ({Guid.CreateVersion7()}, {register.OrgId}, {register.DeviceId}, {register.BranchId},
                      {line.ProductId}, {saleId}, {(saleId is null ? (Guid?)null : line.OriginalLineId)},
                      {refund.Id}, {line.Id}, {line.Tax.QuantityThousandths}, 'return', {refund.At})
                    """
                );
            var audit = new JsonObject
            {
                ["refundId"] = refund.Id.ToString(),
                ["originalSaleId"] = original.Id.ToString(),
                ["origin"] = found.Here ? "local" : "server",
                ["tender"] = refund.Tender.Kind,
                ["total"] = refund.Total,
                ["lines"] = new JsonArray([
                    .. refund.Lines.Select(l => new JsonObject
                    {
                        ["originalLineId"] = l.OriginalLineId.ToString(),
                        ["quantityThousandths"] = l.Tax.QuantityThousandths,
                    }),
                ]),
            };
            return (receipt, new LocalAudit(audit, "refund", refund.Id, refund.ApproverId, refund.Reason));
        });
}
