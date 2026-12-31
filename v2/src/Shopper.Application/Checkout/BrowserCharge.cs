using System.Text.Json.Nodes;
using Shopper.Application.Customers;
using Shopper.Application.Payments;
using Shopper.Application.Sales;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

/// <summary>
/// Takes money for a browser basket, all at once or in parts. The basket's id becomes the sale's id, so pressing twice,
/// or asking again after a lost answer, finds the sale that was made.
/// </summary>
public sealed class BrowserCharge(CommandRunner commands, MomoPayments momo, string appVersion)
{
    /// <summary>Adds the payments, and records the sale once they cover it. With no payments it only finishes.</summary>
    /// <returns>The sale, or null while there is more to pay or a payer has yet to approve.</returns>
    public Task<Guid?> ChargeAsync(
        Cashier cashier,
        Guid basketId,
        int revision,
        IReadOnlyList<Payment> payments,
        CancellationToken ct
    ) =>
        commands.RunAsync(
            "sale.accept",
            cashier.Context(appVersion),
            async scope =>
            {
                if (await SoldAsync(scope, cashier, basketId, ct))
                    return new Outcome<Guid?>(basketId, null);
                var open = await RequireAsync(scope, cashier, basketId, revision, ct);
                // Part payments too: that cash is already in the drawer.
                var shift = await ShiftBook.RequireAsync(scope, cashier, ct);
                var taking = new BasketTenders(scope, cashier, open, momo);
                foreach (var payment in payments)
                    await taking.AddAsync(payment, ct);
                var tenders = taking.Tenders;
                var settlement = SaleBuilder.TrySettle(open.Quote, tenders, open.Rounding);
                if (tenders.Count == 0 || (payments.Count == 0 && settlement.Balance > 0))
                    throw new RuleException("TENDER_INSUFFICIENT", "The payment does not cover the total yet.");
                if (settlement.Balance > 0 || taking.Waiting)
                {
                    if (payments.Count == 0)
                        throw new RuleException("PAYMENT_UNCONFIRMED", "The customer has not approved the MoMo payment yet.");
                    var part = open.Basket with { Tenders = tenders };
                    await part.SaveAsync(scope, cashier, ct);
                    await scope.AuditAsync("basket.tender.add", part.Audit(Describe(payments, settlement)), ct);
                    return new Outcome<Guid?>(null, null);
                }
                // The basket may have waited longer than its money was set aside for.
                foreach (var tender in tenders.Where(t => t.Kind is TenderKinds.Credit or TenderKinds.Loyalty))
                    if (await Hold.FindAsync(scope, tender.Id, ct) is { } hold)
                        await AccountHolds.RenewAsync(scope, hold, ct);
                var sale = await BuildAsync(scope, cashier, open, tenders, settlement, ct);
                var recorded = await SaleAcceptance.AcceptAsync(scope, cashier.Register, sale, cashier.Proof, ct);
                await ShiftBook.LinkAsync(scope, shift, ShiftBook.Sale, basketId, ct);
                await scope.Db.ExecuteAsync(
                    $"UPDATE register_basket SET sold_at = now(), updated_at = now() WHERE org_id = {scope.OrgId} AND id = {basketId}",
                    ct
                );
                return new Outcome<Guid?>(basketId, recorded.Audit);
            },
            ct
        );

    /// <summary>Takes one payment off again. A confirmed wallet payment stays unless the basket cannot settle.</summary>
    public Task RemoveAsync(Cashier cashier, Guid tenderId, CancellationToken ct) =>
        commands.RunAsync(
            "basket.tender.remove",
            cashier.Context(appVersion),
            async scope =>
            {
                var open = await OpenBasket.ReadAsync(scope.Db, cashier, ct);
                if (open.Basket.Tenders.FirstOrDefault(t => t.Id == tenderId) is not { } tender)
                    return new Outcome<bool>(false, null);
                if (open.StatusOf(tender) == MomoStatus.Confirmed && !open.Overpaid)
                    throw new RuleException(
                        "TENDER_ACTIVE",
                        "The customer already paid this by MoMo. Finish the sale, then refund it."
                    );
                if (tender.Kind is TenderKinds.Credit or TenderKinds.Loyalty)
                    await AccountHolds.FreeAsync(scope, tenderId, ct);
                var left = open.Basket with { Tenders = [.. open.Tenders.Where(t => t.Id != tenderId)] };
                await left.SaveAsync(scope, cashier, ct);
                var audit = new JsonObject { ["tenderId"] = tenderId.ToString(), ["kind"] = tender.Kind };
                return new Outcome<bool>(true, left.Audit(audit));
            },
            ct
        );

    /// <summary>A lost reply is resolved under the same lock as the original charge. Never submit a new payment here.</summary>
    public Task<bool> CheckAsync(Cashier cashier, Guid basketId, CancellationToken ct) =>
        commands.RunAsync<bool>(
            "basket.check",
            cashier.Context(appVersion),
            async scope =>
                new(
                    await scope.Db.FirstAsync(
                        $"SELECT true FROM sale WHERE org_id={scope.OrgId} AND device_id={cashier.Register.DeviceId} AND id={basketId}",
                        r => r.GetBoolean(0),
                        ct
                    ),
                    null
                ),
            ct
        );

    private static Task<bool> SoldAsync(CommandScope scope, Cashier cashier, Guid basketId, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"""
            SELECT true FROM sale WHERE org_id = {scope.OrgId} AND id = {basketId}
              AND device_id = {cashier.Register.DeviceId} AND cashier_id = {cashier.UserId}
            """,
            r => r.GetBoolean(0),
            ct
        );

    private static async Task<OpenBasket> RequireAsync(
        CommandScope scope,
        Cashier cashier,
        Guid basketId,
        int revision,
        CancellationToken ct
    )
    {
        var open = await OpenBasket.ReadAsync(scope.Db, cashier, ct);
        return (open.Basket.Id, open.Basket.Revision) == (basketId, revision)
            ? open
            : throw new RuleException("BASKET_CHANGED", "The basket changed on another screen. Check it and charge again.");
    }

    private async Task<SaleEvent> BuildAsync(
        CommandScope scope,
        Cashier cashier,
        OpenBasket open,
        List<SaleTender> tenders,
        Settlement settlement,
        CancellationToken ct
    )
    {
        var now = IsoTime.Truncate(DateTimeOffset.UtcNow);
        var number = await BrowserReceipts.NextAsync(scope, cashier.Register.DeviceId, ct);
        return SaleBuilder.Build(
            open.Basket.Id,
            cashier.Seller(appVersion),
            open.Quote,
            settlement,
            tenders,
            (number, false),
            now,
            now,
            open.Customer?.OnSale()
        );
    }

    private static JsonObject Describe(IReadOnlyList<Payment> payments, Settlement settlement) =>
        new() { ["kinds"] = new JsonArray([.. payments.Select(p => JsonValue.Create(p.Kind))]), ["left"] = settlement.Balance };
}
