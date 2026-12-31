using Npgsql;
using Shopper.Application.Checkout;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Persistence;

namespace Shopper.Apps.Aster.Pages;

/// <param name="ListPrice">Only on a line whose price was changed.</param>
public sealed record BasketLine(
    Guid Id,
    string Name,
    string Unit,
    long Quantity,
    long UnitPrice,
    long? ListPrice,
    long Discount,
    long Total,
    string? Problem
);

/// <summary>The basket as the page shows it. Every figure is worked out here, including what cash rounds to.</summary>
/// <param name="Left">Still to pay by anything but cash.</param>
/// <param name="CashDue">Still to pay in cash, rounded.</param>
/// <param name="Rounding">What the cash already in takes off the total or adds to it, so the parts add up.</param>
/// <param name="Awaited">What payers have yet to approve on their phones.</param>
/// <param name="Unused">MoMo this cashier asked for that is on no sale, such as one approved after they gave up.</param>
public sealed record BasketView(
    Guid Id,
    int Revision,
    IReadOnlyList<BasketLine> Lines,
    long Tax,
    long Total,
    long Left,
    long CashDue,
    IReadOnlyList<long> CashChoices,
    bool Sellable,
    bool Overpaid,
    long Rounding,
    long Awaited,
    IReadOnlyList<TenderView> Tenders,
    BasketCustomer? Customer,
    IReadOnlyList<MomoView> Unused
)
{
    public static BasketView Of(OpenBasket open, IReadOnlyList<MomoView> unused, bool twin, bool editable)
    {
        var (gross, tenders) = (open.Quote.Totals.Gross, open.Tenders);
        var overpaid = open.Overpaid;
        var settled = overpaid ? null : Settlement.Of(gross, tenders, open.Rounding);
        var left = settled?.Balance ?? 0;
        var due = overpaid ? 0 : Settlement.Of(gross, tenders, open.Rounding, payingCash: true).Balance;
        var used = open.Basket.Tenders.Select(t => t.Reference).ToHashSet();
        return new BasketView(
            open.Basket.Id,
            open.Basket.Revision,
            [.. open.Quote.Lines.Select(Line)],
            open.Quote.Totals.Levies,
            gross,
            left,
            due,
            LikelyCash.For(due),
            open.Quote.Sellable,
            overpaid,
            settled?.RoundingLine ?? 0,
            Money.Sum(open.Basket.Tenders.Where(open.Awaits).Select(t => t.Amount)),
            [.. open.Basket.Tenders.Select(t => TenderView.Of(t, open))],
            BasketCustomer.Of(open, left, twin, editable),
            [.. unused.Where(p => p.Status == MomoStatus.Confirmed && !used.Contains(p.Reference))]
        );
    }

    private static BasketLine Line(QuotedLine quoted) =>
        quoted.Line is { } line
            ? new BasketLine(
                line.Id,
                line.Name,
                line.BaseUnit,
                line.Tax.QuantityThousandths,
                line.Tax.UnitPrice,
                line.Override?.ListPrice,
                line.Discount,
                line.Tax.Gross,
                null
            )
            : new BasketLine(
                quoted.Draft.Id,
                quoted.Name,
                "each",
                quoted.Draft.QuantityThousandths,
                0,
                null,
                0,
                0,
                quoted.Message
            );
}

/// <param name="Status">For MoMo: pending, otp, confirmed, failed or expired.</param>
public sealed record TenderView(
    Guid Id,
    string Kind,
    long Amount,
    string? Detail,
    string? Status,
    string? Reference,
    string? Problem
)
{
    public static TenderView Of(SaleTender tender, OpenBasket open)
    {
        var momo = tender.Reference is { } reference ? open.Momo.GetValueOrDefault(reference) : null;
        var detail = tender.Kind switch
        {
            TenderKinds.Card => tender.Last4 is { } last ? $"•••• {last}" : tender.ApprovalCode,
            TenderKinds.Momo => momo is { } paid ? $"{Network(paid.Network)} •••• {paid.Phone[^4..]}" : null,
            TenderKinds.Loyalty => $"{tender.Points:N0} points",
            _ => null,
        };
        return new TenderView(
            tender.Id,
            tender.Kind,
            tender.Amount,
            detail,
            open.StatusOf(tender),
            tender.Reference,
            momo?.FailureReason
        );
    }

    private static string Network(string code) =>
        code switch
        {
            "mtn" => "MTN",
            "telecel" => "Telecel",
            _ => "AT",
        };
}

/// <param name="Available">What they may still put on account; null when they may not buy that way.</param>
/// <param name="Points">What they have; <paramref name="UsablePoints"/> is what this basket can take.</param>
public sealed record BasketCustomer(
    Guid Id,
    string Name,
    string Phone,
    bool Twin,
    long? Available,
    int Points,
    int UsablePoints,
    long PointValue,
    Customer? Editable
)
{
    public static BasketCustomer? Of(OpenBasket open, long left, bool twin, bool editable) =>
        open is not { Customer: { } customer, Account: { } account }
            ? null
            : new BasketCustomer(
                customer.Id,
                customer.BusinessName ?? customer.Name,
                customer.Phone,
                twin,
                account.Eligible ? account.Available : null,
                account.Points,
                account.LoyaltyEnabled ? Math.Max(0, Loyalty.Usable(account.Points, account.PointValue, left)) : 0,
                account.PointValue,
                editable ? customer : null
            );
}

public sealed record RegisterView(string Name, string Branch, string Code);

public sealed record BranchChoice(Guid Id, string Name)
{
    public static async Task<IReadOnlyList<BranchChoice>> AllAsync(
        NpgsqlDataSource source,
        Guid orgId,
        Guid[] branches,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.QueryAsync(
            $"SELECT id, name FROM branch WHERE org_id = {orgId} AND (cardinality({branches}) = 0 OR id = ANY({branches})) ORDER BY name, id",
            r => new BranchChoice(r.GetGuid(0), r.GetString(1)),
            ct
        );
    }
}
