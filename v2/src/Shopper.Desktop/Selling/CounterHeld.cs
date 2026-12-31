using System.Text.Json.Nodes;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Selling;

/// <summary>Putting a sale aside while the next customer is served.</summary>
public sealed partial class Counter
{
    private const int LongestName = 60;

    public Task<BasketView> HoldAsync(Cashier cashier, string? name)
    {
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.Sell, server);
        return commands.RunAsync("till.draft.hold", cashier.Actor(device), db =>
        {
            var basket = BasketRows.Open(db, register, cashier.UserId);
            if (basket is not { Lines.Count: > 0 })
                throw new RuleException("DRAFT_EMPTY", "There is nothing to hold yet.");
            if (basket.Payments.Any(p => p.Counts && p.Tender.Kind == TenderKinds.Momo))
                throw new RuleException("TENDER_ACTIVE", "A MoMo payment is on this sale. Finish it instead.");
            // What an account payment sets aside lapses within the hour, so a held sale could not spend it later.
            if (basket.Payments.Any(p => p.OnAccount))
                throw new RuleException("TENDER_ACTIVE", "Take the account or points payment off before holding.");
            var label = name?.Trim() is { Length: > 0 } typed ? typed[..Math.Min(LongestName, typed.Length)] : null;
            db.Execute(
                $"""
                UPDATE sale_draft SET status = 'held', name = {label}, held_at = {at}, updated_at = {at}, revision = revision + 1
                WHERE id = {basket.Id}
                """
            );
            return (View(db, cashier, at), new LocalAudit(new JsonObject { ["name"] = label }, "draft", basket.Id));
        });
    }

    public Task<BasketView> RecallAsync(Cashier cashier, Guid basketId)
    {
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.Sell, server);
        return commands.RunAsync("till.draft.resume", cashier.Actor(device), db =>
        {
            var open = BasketRows.Open(db, register, cashier.UserId);
            if (open is { Lines.Count: > 0 } or { Payments.Count: > 0 })
                throw new RuleException("DRAFT_BUSY", "Hold or finish the open sale first.");
            if (open is not null)
                BasketRows.Delete(db, open.Id);
            var found = db.Execute(
                $"""
                UPDATE sale_draft SET status = 'open', held_at = NULL, updated_at = {at}, revision = revision + 1
                WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND branch_id = {register.BranchId}
                  AND cashier_id = {cashier.UserId} AND id = {basketId} AND status = 'held'
                """
            );
            if (found == 0)
                throw new RuleException("DRAFT_UNKNOWN", "That sale is no longer held.");
            var payload = new JsonObject { ["draftId"] = basketId.ToString() };
            return (View(db, cashier, at), new LocalAudit(payload, "draft", basketId));
        });
    }

    public Task<List<HeldSale>> HeldAsync(Cashier cashier) =>
        store.ReadAsync(db =>
            db.Query(
                $"""
                SELECT d.id, d.name, coalesce(c.business_name, c.name),
                  (SELECT count(*) FROM sale_draft_line l WHERE l.draft_id = d.id),
                  coalesce((SELECT p.name FROM sale_draft_line l JOIN product_lookup p ON p.org_id = l.org_id
                    AND p.product_id = l.product_id WHERE l.draft_id = d.id ORDER BY l.position LIMIT 1), ''),
                  coalesce((SELECT sum(t.amount) FROM sale_draft_tender t WHERE t.draft_id = d.id AND t.status = 'applied'), 0),
                  d.held_at
                FROM sale_draft d LEFT JOIN customer_lookup c ON c.org_id = d.org_id AND c.customer_id = d.customer_id
                WHERE d.org_id = {register.OrgId} AND d.device_id = {register.DeviceId} AND d.branch_id = {register.BranchId}
                  AND d.cashier_id = {cashier.UserId} AND d.status = 'held' ORDER BY d.held_at
                """,
                r => new HeldSale(r.Id(0), r.Text(1), r.Text(2), r.GetInt32(3), r.GetString(4), r.GetInt64(5), r.Time(6))
            )
        );
}
