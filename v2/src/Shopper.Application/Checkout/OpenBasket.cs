using Npgsql;
using Shopper.Application.Catalogue;
using Shopper.Application.Customers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Persistence;

namespace Shopper.Application.Checkout;

/// <summary>The open basket priced now, with what its MoMo payments came to and what its customer may spend.</summary>
/// <param name="Momo">The payments behind its MoMo tenders, by reference.</param>
public sealed record OpenBasket(
    Basket Basket,
    Quote Quote,
    string Rounding,
    IReadOnlyDictionary<string, MomoView> Momo,
    Customer? Customer,
    AccountView? Account
)
{
    /// <summary>The payments that count: all but a MoMo that was declined or ran out of time.</summary>
    public List<SaleTender> Tenders => [.. Basket.Tenders.Where(Counts)];

    /// <summary>Prices can fall while a wallet request is waiting. Only cash can give change.</summary>
    public bool Overpaid => Money.Sum(Tenders.Where(t => t.Kind != TenderKinds.Cash).Select(t => t.Amount)) > Quote.Totals.Gross;

    /// <summary>A payer still has to approve on their phone.</summary>
    public bool Waiting => Basket.Tenders.Any(Awaits);

    public bool Awaits(SaleTender tender) => StatusOf(tender) is MomoStatus.Pending or MomoStatus.Code;

    public string? StatusOf(SaleTender tender) =>
        tender.Kind == TenderKinds.Momo ? Momo.GetValueOrDefault(tender.Reference!)?.Status ?? MomoStatus.Failed : null;

    private bool Counts(SaleTender tender) => StatusOf(tender) is not (MomoStatus.Failed or MomoStatus.Expired);

    public static async Task<OpenBasket> ReadAsync(NpgsqlConnection db, Cashier cashier, CancellationToken ct)
    {
        var basket = await Basket.FindAsync(db, cashier, ct) ?? Basket.Empty;
        var (quote, rounding) = await PriceAsync(db, cashier, basket.Lines, ct);
        var (customer, account) = basket.CustomerId is { } id
            ? await CustomerReader.AccountAsync(db, cashier.OrgId, id, ct)
            : default;
        // Two records of one person were joined while they stood at the counter: their money is on the one that stayed.
        if (customer?.MergedIntoId is not null)
        {
            var stayed = await CustomerReader.WinnerAsync(db, customer, ct);
            (customer, account) = await CustomerReader.AccountAsync(db, cashier.OrgId, stayed.Id, ct);
        }
        return new OpenBasket(basket, quote, rounding, await PaymentsAsync(db, cashier, basket, ct), customer, account);
    }

    internal static async Task<(Quote Quote, string Rounding)> PriceAsync(
        NpgsqlConnection db,
        Cashier cashier,
        IReadOnlyList<DraftLine> lines,
        CancellationToken ct
    )
    {
        var refs = await CatalogueReader.ReferencesAsync(db, cashier.OrgId, [.. lines.Select(l => l.ProductId)], ct);
        var quote = Quoting.Basket(refs, cashier.Register.BranchId, IsoTime.Truncate(DateTimeOffset.UtcNow), lines);
        return (quote, refs.Settings.CashRounding);
    }

    private static async Task<Dictionary<string, MomoView>> PaymentsAsync(
        NpgsqlConnection db,
        Cashier cashier,
        Basket basket,
        CancellationToken ct
    )
    {
        var references = basket.Tenders.Select(t => t.Reference).OfType<string>().ToArray();
        if (references.Length == 0)
            return [];
        var found = await db.QueryAsync(
            $"""
            SELECT reference, amount, phone, network, status, failure_reason, updated_at FROM payment
            WHERE org_id = {cashier.OrgId} AND reference = ANY({references})
            """,
            Payments.MomoPayments.Read,
            ct
        );
        return found.ToDictionary(p => p.Reference);
    }
}
