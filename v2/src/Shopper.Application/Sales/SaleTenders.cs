using System.Globalization;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Sales;

/// <summary>Checks that the payments cover the sale exactly, and that its receipt number was issued to this register.</summary>
internal static class SaleTenders
{
    /// <returns>The confirmed MoMo payment behind each MoMo tender, by tender id.</returns>
    public static async Task<Dictionary<Guid, (Guid PaymentId, string Phone)>> CheckAsync(
        CommandScope scope,
        SaleSnapshot sale,
        CancellationToken ct
    )
    {
        // shortcut: v1's remote discount approval is not in v2 yet; such a sale stays on its till, unsent.
        if (sale.DiscountApprovalId is not null)
            throw new RuleException("NOT_SUPPORTED_YET", "Remotely approved discounts cannot be uploaded to this version yet.");
        var rounding = sale.CashRounding == 0 ? Settlement.NoRounding : Settlement.RoundToTenPesewas;
        var settled = Settle(sale, rounding);
        var paid = Money.Sum(sale.Tenders.Select(t => t.Amount));
        if (
            settled.Balance != 0
            || (settled.RoundingLine, settled.Total, settled.Change) != (sale.CashRounding, sale.Total, sale.Change)
            || paid != sale.Paid
            || Money.Subtract(paid, sale.Change) != sale.Total
        )
            throw new RuleException("INVALID_TOTALS", "The payments do not match the sale total.");
        if (sale.Total != 0 && sale.Tenders.Any(t => t.Amount == 0))
            throw new RuleException("INVALID_TOTALS", "A payment of zero needs a sale of zero.");
        if (sale.Tenders.DistinctBy(t => t.Id).Count() != sale.Tenders.Count)
            throw new RuleException("INVALID_EVENT", "Two payments of this sale have the same identity.");
        var payments = new Dictionary<Guid, (Guid, string)>();
        foreach (var tender in sale.Tenders.Where(t => t.Kind == TenderKinds.Momo))
        {
            var payment = await PaymentAsync(scope, sale, tender, ct);
            if (payments.Values.Contains(payment))
                throw new RuleException("INVALID_PAYMENT", "One MoMo payment was used twice.");
            payments[tender.Id] = payment;
        }
        return payments;
    }

    private static Settlement Settle(SaleSnapshot sale, string rounding)
    {
        try
        {
            return Settlement.Of(sale.Totals.Gross, sale.Tenders, rounding);
        }
        catch (RuleException refused)
        {
            throw new RuleException("INVALID_TOTALS", refused.Message);
        }
    }

    /// <summary>The payment stays locked until the sale commits, so two uploads cannot both spend it.</summary>
    private static async Task<(Guid, string)> PaymentAsync(
        CommandScope scope,
        SaleSnapshot sale,
        SaleTender tender,
        CancellationToken ct
    )
    {
        // The payer is asked for whole pesewas, so weighed goods at 34.608 are charged 34.61 as on a card machine.
        var charged = Money.RoundCash(tender.Amount, Money.Pesewa);
        var payment = await scope.Db.FirstAsync(
            $"""
            SELECT id, phone FROM payment WHERE org_id = {scope.OrgId} AND reference = {tender.Reference}
              AND branch_id = {sale.BranchId} AND device_id = {sale.DeviceId} AND cashier_id = {sale.CashierId}
              AND status = 'confirmed' AND amount = {charged} FOR UPDATE
            """,
            r => (Id: r.GetGuid(0), Phone: r.GetString(1)),
            ct
        );
        if (payment.Id == Guid.Empty)
            throw new RuleException("INVALID_PAYMENT", "The MoMo payment is not confirmed for this register and amount.");
        var spent = await scope.Db.FirstAsync(
            $"SELECT true FROM sale_tender WHERE org_id = {scope.OrgId} AND payment_id = {payment.Id}",
            r => r.GetBoolean(0),
            ct
        );
        return spent ? throw new RuleException("INVALID_PAYMENT", "That MoMo payment already paid for another sale.") : payment;
    }

    /// <summary>A receipt or credit note takes its number from the blocks issued to its register.</summary>
    public static async Task CheckReceiptAsync(
        CommandScope scope,
        Guid deviceId,
        string? receipt,
        bool overflow,
        CancellationToken ct
    )
    {
        if (receipt is null)
            return;
        var codes = await scope.Db.FirstAsync(
            $"""
            SELECT b.code, d.code FROM device d JOIN branch b ON b.org_id = d.org_id AND b.id = d.branch_id
            WHERE d.org_id = {scope.OrgId} AND d.id = {deviceId}
            """,
            r => (Branch: r.GetString(0), Device: r.GetString(1)),
            ct
        );
        var digits = receipt[(receipt.LastIndexOf('-') + 1)..].TrimStart('X');
        if (
            !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            || number < 1
            || receipt != ReceiptNumber.Format(codes.Branch, codes.Device, number, overflow)
        )
            throw new RuleException("SCOPE", "This receipt number belongs to another register.");
        if (overflow)
            return;
        var issued = await scope.Db.FirstAsync(
            $"""SELECT true FROM receipt_block WHERE org_id = {scope.OrgId} AND device_id = {deviceId} AND start <= {number} AND "end" >= {number}""",
            r => r.GetBoolean(0),
            ct
        );
        if (!issued)
            throw new RuleException("INVALID_EVENT", "This receipt number was never issued to this register.");
    }
}
