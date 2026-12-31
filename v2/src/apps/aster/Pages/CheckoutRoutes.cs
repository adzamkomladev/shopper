using System.Globalization;
using Shopper.Application.Access;
using Shopper.Application.Checkout;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;

namespace Shopper.Apps.Aster.Pages;

public sealed record RegisterForm(Guid BranchId, string? Name);

public sealed record AddLineForm(string? Code);

public sealed record QuantityForm(string? Quantity);

/// <param name="Method">Empty to finish a sale that is already paid.</param>
/// <param name="Reference">A MoMo payment that already came in.</param>
public sealed record ChargeForm(
    Guid BasketId,
    int Revision,
    string? Method = null,
    string? Received = null,
    string? ApprovalCode = null,
    string? Last4 = null,
    string? Phone = null,
    string? Network = null,
    string? Points = null,
    string? Reference = null
);

internal static class CheckoutRoutes
{
    public static void MapCheckout(this IEndpointRouteBuilder pages)
    {
        pages.MapGet("/checkout", CheckoutPage.Handle).Needs(Permissions.Sell).WithName("checkout");
        pages.MapPost("/checkout/register", EnrollAsync).Needs(Permissions.EnrollDevice).WithName("checkout.register");
        pages.MapPost("/checkout/lines", AddAsync).Needs(Permissions.Sell).WithName("checkout.lines.add");
        pages.MapPost("/checkout/price", LinePrices.ApplyAsync).Needs(Permissions.Sell).WithName("checkout.price");
        pages.MapPatch("/checkout/lines/{id:guid}", QuantityAsync).Needs(Permissions.Sell).WithName("checkout.lines.quantity");
        pages.MapDelete("/checkout/lines/{id:guid}", RemoveAsync).Needs(Permissions.Sell).WithName("checkout.lines.remove");
        pages.MapDelete("/checkout/lines", ClearAsync).Needs(Permissions.Sell).WithName("checkout.lines.clear");
        pages.MapGet("/checkout/charges/{id:guid}", CheckAsync).Needs(Permissions.Sell).WithName("checkout.check");
        pages.MapPost("/checkout/charge", ChargeAsync).Needs(Permissions.Sell).WithName("checkout.charge");
        pages.MapDelete("/checkout/tenders/{id:guid}", UndoAsync).Needs(Permissions.Sell).WithName("checkout.tenders.remove");
        pages.MapCounter();
    }

    private static async Task<IResult> EnrollAsync(
        RegisterForm form,
        HttpContext http,
        BrowserRegister registers,
        CancellationToken ct
    )
    {
        var name = form.Name?.Trim() is { Length: > 0 and <= 60 } typed
            ? typed
            : throw new RuleException("MALFORMED", "Name this register.");
        await registers.EnrollAsync(http, WebUser.Of(http), form.BranchId, name, ct);
        return Results.Redirect("/checkout");
    }

    private static async Task<IResult> AddAsync(
        AddLineForm form,
        HttpContext http,
        BrowserRegister registers,
        BrowserCheckout checkout,
        CancellationToken ct
    )
    {
        var code = form.Code?.Trim() is { Length: > 0 and <= 128 } typed
            ? typed
            : throw new RuleException("MALFORMED", "Scan or type a product.");
        var touched = await checkout.AddAsync(await registers.CashierAsync(http, WebUser.Of(http), ct), code, ct);
        return Back("/checkout").WithFlash("touched", touched.ToString());
    }

    private static async Task<IResult> QuantityAsync(
        Guid id,
        QuantityForm form,
        HttpContext http,
        BrowserRegister registers,
        BrowserCheckout checkout,
        CancellationToken ct
    )
    {
        var thousandths = Quantity.TryParse(form.Quantity, out var typed)
            ? typed
            : throw new RuleException("QUANTITY_INVALID", "Enter a quantity like 3 or 0.75.");
        await checkout.SetQuantityAsync(await registers.CashierAsync(http, WebUser.Of(http), ct), id, thousandths, ct);
        return Back("/checkout");
    }

    private static async Task<IResult> RemoveAsync(
        Guid id,
        HttpContext http,
        BrowserRegister registers,
        BrowserCheckout checkout,
        CancellationToken ct
    )
    {
        await checkout.RemoveAsync(await registers.CashierAsync(http, WebUser.Of(http), ct), id, ct);
        return Back("/checkout");
    }

    private static async Task<IResult> ClearAsync(
        HttpContext http,
        BrowserRegister registers,
        BrowserCheckout checkout,
        CancellationToken ct
    )
    {
        await checkout.ClearAsync(await registers.CashierAsync(http, WebUser.Of(http), ct), ct);
        return Back("/checkout");
    }

    private static async Task<IResult> CheckAsync(
        Guid id,
        HttpContext http,
        BrowserRegister registers,
        BrowserCharge charge,
        CancellationToken ct
    )
    {
        var cashier = await registers.CashierAsync(http, WebUser.Of(http), ct);
        http.Response.Headers.CacheControl = "private, no-store";
        return Results.Redirect(await charge.CheckAsync(cashier, id, ct) ? $"/sales/{id}" : "/checkout");
    }

    /// <summary>Answers with the saved sale's own page, or the basket again while there is more to pay.</summary>
    private static async Task<IResult> ChargeAsync(
        ChargeForm form,
        HttpContext http,
        BrowserRegister registers,
        BrowserCharge charge,
        CancellationToken ct
    )
    {
        var payments = string.IsNullOrEmpty(form.Method) ? [] : (Payment[])[PaymentOf(form, form.Method)];
        var cashier = await registers.CashierAsync(http, WebUser.Of(http), ct);
        var saleId = await charge.ChargeAsync(cashier, form.BasketId, form.Revision, payments, ct);
        if (saleId is null)
            return Back("/checkout");
        http.Inertia().Flash("saved", $"/sales/{saleId}");
        return Results.Redirect($"/sales/{saleId}");
    }

    private static async Task<IResult> UndoAsync(
        Guid id,
        HttpContext http,
        BrowserRegister registers,
        BrowserCharge charge,
        CancellationToken ct
    )
    {
        await charge.RemoveAsync(await registers.CashierAsync(http, WebUser.Of(http), ct), id, ct);
        return Back("/checkout");
    }

    private static Payment PaymentOf(ChargeForm form, string method)
    {
        if (method == TenderKinds.Loyalty)
            return int.TryParse(form.Points?.Replace(",", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var points)
                ? new Payment(method, 0, Points: points)
                : throw new RuleException("TENDER_INVALID", "Enter the points to use, as a whole number.");
        if (form.Reference is { Length: > 0 } earlier)
            return new Payment(method, 0, Reference: earlier);
        var amount =
            Money.TryParse(form.Received, out var typed) && typed % Money.Pesewa == 0
                ? typed
                : throw new RuleException("TENDER_INVALID", "Enter the amount received, like 200 or 45.50.");
        return method == TenderKinds.Card
            ? new Payment(method, amount, form.ApprovalCode?.Trim(), Blank(form.Last4))
            : new Payment(method, amount, Phone: form.Phone, Network: form.Network);
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
