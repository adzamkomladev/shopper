using Shopper.Contracts;
using Shopper.Desktop.Customers;
using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Selling;

/// <param name="Status">"applied" for money in hand; a MoMo payment has its own <see cref="MomoStatus"/>.</param>
/// <param name="Phone">Who was asked for a MoMo payment, last four digits only.</param>
/// <param name="Problem">Why a MoMo payment did not happen.</param>
public sealed record BasketPayment(
    SaleTender Tender,
    string Status,
    string? Phone = null,
    string? Problem = null,
    DateTimeOffset At = default
)
{
    public const string Applied = "applied";

    /// <summary>The payer still has to approve on their phone, or read out a code.</summary>
    public bool Waiting => Status is MomoStatus.Pending or MomoStatus.Code;

    /// <summary>Money taken, or on its way: all but a MoMo that was declined or ran out of time.</summary>
    public bool Counts => Status is not (MomoStatus.Failed or MomoStatus.Expired);

    public bool OnAccount => Tender.Kind is TenderKinds.Credit or TenderKinds.Loyalty;
}

/// <summary>The open basket, priced now, with what has been paid towards it.</summary>
/// <param name="Id">Which basket. Two of them can have the same revision.</param>
/// <param name="Touched">The line the last change was about, so the screen can point at it.</param>
public sealed record BasketView(
    Guid Id,
    int Revision,
    Quote Quote,
    IReadOnlyList<BasketPayment> Payments,
    string Rounding,
    LocalCustomer? Customer = null,
    Guid? Touched = null
)
{
    public static readonly BasketView Empty = new(Guid.Empty, 0, new Quote([], SaleTotals.Zero), [], Settlement.NoRounding);

    public IReadOnlyList<SaleTender> Tenders => [.. Payments.Where(p => p.Counts).Select(p => p.Tender)];

    public bool Waiting => Payments.Any(p => p.Waiting);

    public long Awaited => Money.Sum(Payments.Where(p => p.Waiting).Select(p => p.Tender.Amount));

    /// <summary>What card, MoMo and account took above the total, which a price that fell since can cause. It gives no change.</summary>
    public long Overpaid => Math.Max(0, Money.Subtract(NotCash, Quote.Totals.Gross));

    private long NotCash => Money.Sum(Tenders.Where(t => t.Kind != TenderKinds.Cash).Select(t => t.Amount));

    /// <summary>Every payment is in and covers the total: nothing is left but to finish.</summary>
    public bool Covered =>
        Quote.Lines.Count > 0 && Tenders.Count > 0 && !Waiting && Overpaid == 0 && Due(TenderKinds.Card).Balance == 0;

    /// <summary>What is left to pay. Cash rounds to what coins can give, so it may differ by a few pesewas.</summary>
    public Settlement Due(string kind) =>
        Settlement.Of(Math.Max(Quote.Totals.Gross, NotCash), Tenders, Rounding, kind == TenderKinds.Cash);
}

/// <summary>Either the basket with what is still to pay, or the finished sale.</summary>
public sealed record PaymentTaken(BasketView Basket, ReceiptDocument? Receipt);

/// <summary>A sale put aside, as the cashier picks it from a list.</summary>
public sealed record HeldSale(Guid Id, string? Name, string? Customer, int Items, string First, long Paid, DateTimeOffset HeldAt);
