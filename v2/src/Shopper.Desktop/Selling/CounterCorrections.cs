using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Selling;

/// <summary>Taking back what was not meant: a payment typed wrong, or a customer who walked away.</summary>
public sealed partial class Counter
{
    /// <summary>
    /// Takes a payment off an unfinished basket. The cashier hands the money back, and what was set aside on an account is
    /// freed. A MoMo that went through has the customer's money, so it stays, unless it is more than the sale now costs: then
    /// it waits, on no sale, for one it fits.
    /// </summary>
    public async Task<BasketView> RemoveTenderAsync(Cashier cashier, Guid tenderId)
    {
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.Sell, server);
        var (view, kind) = await commands.RunAsync("till.draft.tender.remove", cashier.Actor(device), db =>
        {
            var basket = BasketRows.Open(db, register, cashier.UserId);
            if (basket?.Payments.FirstOrDefault(p => p.Tender.Id == tenderId) is not { Tender: var tender } payment)
                throw new RuleException("TENDER_UNKNOWN", "That payment is no longer on the basket.");
            if (payment.Status == MomoStatus.Confirmed && View(db, cashier, at).Overpaid == 0)
                throw new RuleException("DRAFT_BUSY", "The customer already paid this by MoMo. Finish the sale, then refund it.");
            db.Execute($"DELETE FROM sale_draft_tender WHERE id = {tenderId}");
            BasketRows.Touch(db, basket.Id, at);
            var payload = new JsonObject { ["kind"] = tender.Kind, ["amount"] = tender.Amount };
            return ((View(db, cashier, at), tender.Kind), new LocalAudit(payload, "draft", basket.Id));
        });
        if (kind is TenderKinds.Credit or TenderKinds.Loyalty)
            await ReleaseAsync(cashier, tenderId);
        return view;
    }

    /// <summary>Sets the open basket aside for good. It stays on record with its lines, as v1 kept it.</summary>
    public Task<BasketView> EmptyAsync(Cashier cashier)
    {
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.Sell, server);
        return commands.RunAsync("till.draft.void", cashier.Actor(device), db =>
        {
            // Read by itself: a basket this version cannot charge must still be possible to empty.
            var (id, paid) = db.First(
                $"""
                SELECT d.id, (SELECT count(*) FROM sale_draft_tender t WHERE t.draft_id = d.id AND t.status NOT IN ('failed', 'expired'))
                FROM sale_draft d WHERE d.org_id = {register.OrgId} AND d.device_id = {register.DeviceId}
                  AND d.branch_id = {register.BranchId} AND d.cashier_id = {cashier.UserId} AND d.status = 'open'
                """,
                r => (r.Id(0), r.GetInt32(1))
            );
            if (id == Guid.Empty)
                throw new RuleException("BASKET_EMPTY", "The basket is already empty.");
            if (paid > 0)
                throw new RuleException("BASKET_PAID", "Give the payments back first, then empty the basket.");
            const string reason = "Emptied at the till";
            db.Execute(
                $"""
                UPDATE sale_draft SET status = 'voided', void_reason = {reason}, voided_at = {at}, updated_at = {at},
                  revision = revision + 1 WHERE id = {id}
                """
            );
            return (View(db, cashier, at), new LocalAudit(new JsonObject { ["reason"] = reason }, "draft", id));
        });
    }
}
