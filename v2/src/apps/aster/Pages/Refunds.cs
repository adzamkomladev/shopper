using System.Text.Json;
using Npgsql;
using Shopper.Application.Checkout;
using Shopper.Application.Refunds;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Persistence;

namespace Shopper.Apps.Aster.Pages;

/// <param name="Left">Sold and not yet returned, in thousandths.</param>
public sealed record RefundableLine(Guid Id, string Name, string Unit, long Sold, long Left, long Gross, bool FinalSale);

public sealed record RefundableSale(
    Guid Id,
    string Receipt,
    DateTimeOffset At,
    string? Customer,
    IReadOnlyList<RefundableLine> Lines,
    IReadOnlyList<string> PaidBy,
    bool NeedsManager
);

/// <summary>What the chosen goods pay back. What went on account or was paid in points goes back there first.</summary>
public sealed record RefundQuote(long Total, long Rounding, long Account, int Points, long PointsValue, string? Problem);

public sealed record RefundsPage(
    bool Register,
    string Receipt,
    RefundableSale? Sale,
    [property: InertiaPropType(typeof(RefundQuote))] InertiaProp Quote,
    IReadOnlyList<Manager> Managers
) : IInertiaPage
{
    public static string Component => "refunds";

    /// <param name="take">What is coming back, as "line:thousandths" pairs.</param>
    internal static async Task<IResult> Handle(
        string? receipt,
        string? take,
        string? method,
        HttpContext http,
        BrowserRegister registers,
        BrowserRefunds refunds,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var user = WebUser.Of(http);
        var number = receipt?.Trim().ToUpperInvariant() ?? "";
        if (!user.Permissions.Contains(Permissions.Sell) || await registers.ScopeAsync(http, user, ct) is not { } register)
            return Render(new RefundsPage(false, number, null, Prop(() => (RefundQuote?)null), []));
        var cashier = await registers.CashierAsync(http, user, ct);
        await using var db = await source.OpenConnectionAsync(ct);
        var sold = number == "" ? null : await RefundLookup.ByReceiptAsync(db, user.OrgId, register.StoreId, number, ct);
        return Render(
            new RefundsPage(
                true,
                number,
                sold is null ? null : Describe(sold),
                Prop(async ct => sold is null ? null : await QuoteAsync(refunds, cashier, sold, take, method, ct)),
                user.Permissions.Contains(Permissions.ApproveRefund) ? [] : await BrowserRefunds.ManagersAsync(db, cashier, ct)
            )
        );
    }

    private static RefundableSale Describe(SoldSale sold) =>
        new(
            sold.Sale.Id,
            sold.Sale.ReceiptNumber!,
            sold.OccurredAt,
            sold.Sale.Customer?.LegalName,
            [
                .. sold.Sale.Lines.Select(l => new RefundableLine(
                    l.Id,
                    l.Name,
                    l.BaseUnit,
                    l.Tax.QuantityThousandths,
                    sold.Left(l),
                    l.Tax.Gross,
                    sold.FinalSale.GetValueOrDefault(l.ProductId)
                )),
            ],
            [.. sold.Sale.Tenders.Select(t => t.Kind).Distinct()],
            BrowserRefunds.Policy.NeedsManager(sold, DateTimeOffset.UtcNow)
        );

    private static async Task<RefundQuote?> QuoteAsync(
        BrowserRefunds refunds,
        Cashier cashier,
        SoldSale sold,
        string? take,
        string? method,
        CancellationToken ct
    )
    {
        var lines = RefundForm.Parse(take);
        if (lines.Count == 0)
            return null;
        try
        {
            var order = new RefundOrder(Guid.CreateVersion7(), sold.Sale.Id, lines, method ?? TenderKinds.Cash, "");
            var refund = await refunds.PreviewAsync(cashier, sold, order, ct);
            return new RefundQuote(
                refund.Total,
                refund.CashRounding,
                refund.AccountCredit,
                refund.PointsReturned,
                refund.PointsValue,
                null
            );
        }
        catch (RuleException refused)
        {
            return new RefundQuote(0, 0, 0, 0, 0, refused.Message);
        }
    }
}

public sealed record RefundForm(
    Guid Id,
    Guid SaleId,
    string? Take,
    string? Method,
    string? Reason,
    string? CardReference = null,
    Guid? ManagerId = null,
    string? Pin = null,
    Guid? ApprovalId = null
)
{
    public RefundOrder Order =>
        new(Id, SaleId, Parse(Take), Method ?? TenderKinds.Cash, Reason ?? "", CardReference, ManagerId, Pin, ApprovalId);

    /// <summary>Reads "line:thousandths" pairs. Anything else is left out, and the refund then says it is empty.</summary>
    public static List<ReturnedLine> Parse(string? take) =>
        [
            .. (take ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Split(':'))
                .Where(p => p.Length == 2 && Guid.TryParse(p[0], out _) && long.TryParse(p[1], out _))
                .Select(p => new ReturnedLine(Guid.Parse(p[0]), long.Parse(p[1]))),
        ];
}

internal static class RefundRoutes
{
    public static void MapRefunds(this IEndpointRouteBuilder pages)
    {
        pages.MapGet("/refunds", RefundsPage.Handle).Needs(Permissions.RequestRefund).WithName("refunds");
        pages.MapPost("/refunds", MakeAsync).Needs(Permissions.RequestRefund).WithName("refunds.make");
        pages
            .MapGet("/refunds/{id:guid}/receipt.pdf", CreditNotes.DownloadAsync)
            .Needs(Permissions.RequestRefund)
            .WithName("refunds.download");
        pages.MapGet("/refunds/{id:guid}", ShowAsync).Needs(Permissions.RequestRefund).WithName("refunds.show");
    }

    private static async Task<IResult> MakeAsync(
        RefundForm form,
        HttpContext http,
        BrowserRegister registers,
        BrowserRefunds refunds,
        CancellationToken ct
    )
    {
        var id = await refunds.RefundAsync(await registers.CashierAsync(http, WebUser.Of(http), ct), form.Order, ct);
        http.Inertia().Flash("saved", $"/refunds/{id}");
        return Results.Redirect($"/refunds/{id}");
    }

    private static async Task<IResult> ShowAsync(Guid id, HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var user = WebUser.Of(http);
        var receipt = await db.FirstAsync(
            $"""
            SELECT receipt::text, EXISTS(SELECT FROM credit_note_receipt WHERE org_id={user.OrgId} AND refund_id={id})
            FROM refund WHERE org_id = {user.OrgId} AND id = {id}
              AND (cardinality({user.Branches}) = 0 OR branch_id = ANY({user.Branches}))
            """,
            r => new { Document = StoredReceipts.Read(r.GetString(0)), Pdf = r.GetBoolean(1) },
            ct
        );
        if (receipt is null)
            return Results.NotFound();
        var stamp = await ReceiptStamp.ReadAsync(db, user.OrgId, id, receipt.Document, ct);
        return Render(new SalePage(receipt.Document, receipt.Pdf ? $"/refunds/{id}/receipt.pdf" : null, stamp));
    }
}
