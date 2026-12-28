using Shopper.Application.Catalogue;
using Shopper.Application.Registers;
using Shopper.Application.Sales;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

/// <summary>
/// Charges a browser basket. The basket's id becomes the sale's id, so pressing twice, or asking again after a lost
/// answer, finds the sale that was made.
/// </summary>
public sealed class BrowserCharge(CommandRunner commands, string appVersion)
{
    public Task<Guid> ChargeAsync(
        Cashier cashier,
        Guid basketId,
        int revision,
        IReadOnlyList<Payment> payments,
        CancellationToken ct
    ) =>
        commands.RunAsync(
            "sale.accept",
            cashier.Register.Context(appVersion) with
            {
                ActorId = cashier.UserId,
                DeviceTime = DateTimeOffset.UtcNow,
            },
            async scope =>
            {
                var sold = await scope.Db.FirstAsync(
                    $"""
                    SELECT true FROM sale WHERE org_id = {scope.OrgId} AND id = {basketId}
                      AND device_id = {cashier.Register.DeviceId} AND cashier_id = {cashier.UserId}
                    """,
                    r => r.GetBoolean(0),
                    ct
                );
                if (sold)
                    return new Outcome<Guid>(basketId, null);
                var basket = await Basket.FindAsync(scope.Db, cashier, ct);
                if (basket?.Id != basketId || basket.Revision != revision)
                    throw new RuleException("BASKET_CHANGED", "The basket changed on another screen. Check it and charge again.");
                var sale = await BuildAsync(scope, cashier, basket, payments, ct);
                var recorded = await SaleAcceptance.AcceptAsync(scope, cashier.Register, sale, cashier.Proof, ct);
                await scope.Db.ExecuteAsync(
                    $"UPDATE register_basket SET sold_at = now(), updated_at = now() WHERE org_id = {scope.OrgId} AND id = {basketId}",
                    ct
                );
                return new Outcome<Guid>(basketId, recorded.Audit);
            },
            ct
        );

    private async Task<SaleEvent> BuildAsync(
        CommandScope scope,
        Cashier cashier,
        Basket basket,
        IReadOnlyList<Payment> payments,
        CancellationToken ct
    )
    {
        // shortcut: MoMo needs a confirmed payment from the provider, which arrives with the payments slice.
        if (payments.Any(p => p.Kind is not (TenderKinds.Cash or TenderKinds.Card)))
            throw new RuleException("NOT_SUPPORTED_YET", "The browser checkout takes cash and card for now.");
        var (register, now) = (cashier.Register, IsoTime.Truncate(DateTimeOffset.UtcNow));
        var refs = await CatalogueReader.ReferencesAsync(scope.Db, scope.OrgId, [.. basket.Lines.Select(l => l.ProductId)], ct);
        var quote = Quoting.Basket(refs, register.BranchId, now, basket.Lines);
        var rounding = refs.Settings.CashRounding;
        List<SaleTender> tenders = [];
        foreach (var p in payments)
        {
            var left = Settlement.Of(quote.Totals.Gross, tenders, rounding, p.Kind == TenderKinds.Cash).Balance;
            var amount = Settlement.Meant(p.Amount, left);
            tenders.Add(new SaleTender(Guid.CreateVersion7(), p.Kind, amount, null, p.ApprovalCode, p.Last4));
        }
        var settlement = SaleBuilder.Settle(quote, tenders, rounding);
        return SaleBuilder.Build(
            basket.Id,
            new Register(
                scope.OrgId,
                register.StoreId,
                register.BranchId,
                register.DeviceId,
                cashier.UserId,
                cashier.SessionId,
                appVersion
            ),
            quote,
            settlement,
            tenders,
            (await NextReceiptAsync(scope, register.DeviceId, ct), false),
            now,
            now
        );
    }

    /// <summary>A browser register draws from its own blocks like any other, so its numbers never meet a till's.</summary>
    private static async Task<string> NextReceiptAsync(CommandScope scope, Guid deviceId, CancellationToken ct)
    {
        var used = await scope.Db.FirstAsync(
            $"SELECT receipt_used FROM device WHERE org_id = {scope.OrgId} AND id = {deviceId} FOR UPDATE",
            r => r.GetInt32(0),
            ct
        );
        var (allocation, _) = await ReceiptBlocks.TopUpAsync(scope, deviceId, used, ct);
        var next = ReceiptNumber.Next(allocation.Blocks, used)!.Value;
        await scope.Db.ExecuteAsync(
            $"UPDATE device SET receipt_used = {next} WHERE org_id = {scope.OrgId} AND id = {deviceId}",
            ct
        );
        return ReceiptNumber.Format(allocation.BranchCode, allocation.DeviceCode, next, false);
    }
}
