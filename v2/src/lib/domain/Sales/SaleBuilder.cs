using Shopper.Domain.Customers;

namespace Shopper.Domain.Sales;

/// <summary>Who is selling, where, and on which build.</summary>
public sealed record Register(
    Guid OrgId,
    Guid StoreId,
    Guid BranchId,
    Guid DeviceId,
    Guid CashierId,
    Guid SessionId,
    string AppVersion
);

/// <summary>Turns a paid basket into the event the server accepts. Native and browser sales are both built here.</summary>
public static class SaleBuilder
{
    /// <summary>Refuses a basket that cannot be charged yet, before a receipt number is spent on it.</summary>
    public static Settlement Settle(Quote quote, IReadOnlyCollection<SaleTender> tenders, string rounding)
    {
        var settlement = TrySettle(quote, tenders, rounding);
        if (tenders.Count == 0 || settlement.Balance > 0)
            throw new RuleException("TENDER_INSUFFICIENT", "The payment does not cover the total yet.");
        return settlement;
    }

    /// <summary>The same checks, for a till that takes one payment at a time and may still have a balance to collect.</summary>
    public static Settlement TrySettle(Quote quote, IReadOnlyCollection<SaleTender> tenders, string rounding)
    {
        if (quote.Lines.Count == 0)
            throw new RuleException("DRAFT_EMPTY", "Scan or add a product first.");
        if (quote.Lines.FirstOrDefault(l => l.Line is null) is { } broken)
            throw new RuleException(broken.Error!, $"Remove {broken.Name}: {broken.Message}");
        if (tenders.FirstOrDefault(t => !SaleShape.IsValid(t)) is { } bad)
            throw new RuleException(
                "TENDER_INVALID",
                bad.Kind == TenderKinds.Card
                    ? "Enter the 4 to 12 character approval code and, if used, the card's last four digits."
                    : "Check the payment details."
            );
        var settlement = Settlement.Of(quote.Totals.Gross, tenders, rounding);
        // A pesewa or two after a card payment rounds to no cash at all, and no payment of nothing can finish a sale.
        return settlement.Total != 0 && tenders.Any(t => t.Amount == 0)
            ? throw new RuleException(
                "TENDER_INVALID",
                "What is left is too little for cash. Take it another way, or take the last payment off and charge it all."
            )
            : settlement;
    }

    /// <param name="deviceTime">The register's own clock.</param>
    /// <param name="at">The same moment by the server's clock.</param>
    public static SaleEvent Build(
        Guid id,
        Register register,
        Quote quote,
        Settlement settlement,
        IReadOnlyList<SaleTender> tenders,
        (string Number, bool Overflow) receipt,
        DateTimeOffset deviceTime,
        DateTimeOffset at,
        SaleCustomer? customer = null
    ) =>
        new(
            SaleEvent.Version,
            SaleEvent.Recorded,
            new SaleSnapshot(
                id,
                id,
                register.OrgId,
                register.DeviceId,
                register.StoreId,
                register.BranchId,
                register.CashierId,
                register.SessionId,
                register.AppVersion,
                deviceTime,
                receipt.Number,
                receipt.Overflow,
                (long)(deviceTime - at).TotalMilliseconds,
                [.. quote.Lines.Select(l => l.Line!)],
                quote.Totals,
                settlement.RoundingLine,
                settlement.Total,
                settlement.Change,
                Money.Add(settlement.Cash, settlement.NonCash),
                customer,
                null,
                tenders
            )
        );
}
