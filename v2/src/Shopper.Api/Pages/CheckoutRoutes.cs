using Shopper.Application.Access;
using Shopper.Application.Checkout;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;

namespace Shopper.Api.Pages;

public sealed record RegisterForm(Guid BranchId, string? Name);

public sealed record AddLineForm(string? Code);

public sealed record QuantityForm(string? Quantity);

public sealed record ChargeForm(
    Guid BasketId,
    int Revision,
    string Method,
    string? Received,
    string? ApprovalCode,
    string? Last4
);

internal static class CheckoutRoutes
{
    public static void MapCheckout(this IEndpointRouteBuilder pages)
    {
        pages.MapGet("/checkout", CheckoutPage.Handle).Needs(Permissions.Sell).WithName("checkout");
        pages.MapPost("/checkout/register", EnrollAsync).Needs(Permissions.EnrollDevice).WithName("checkout.register");
        pages.MapPost("/checkout/lines", AddAsync).Needs(Permissions.Sell).WithName("checkout.lines.add");
        pages.MapPatch("/checkout/lines/{id:guid}", QuantityAsync).Needs(Permissions.Sell).WithName("checkout.lines.quantity");
        pages.MapDelete("/checkout/lines/{id:guid}", RemoveAsync).Needs(Permissions.Sell).WithName("checkout.lines.remove");
        pages.MapDelete("/checkout/lines", ClearAsync).Needs(Permissions.Sell).WithName("checkout.lines.clear");
        pages.MapPost("/checkout/charge", ChargeAsync).Needs(Permissions.Sell).WithName("checkout.charge");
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
        await checkout.AddAsync(await registers.CashierAsync(http, WebUser.Of(http), ct), code, ct);
        return Back("/checkout");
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

    /// <summary>Answers with the saved sale's own page. The browser never declares a sale done by itself.</summary>
    private static async Task<IResult> ChargeAsync(
        ChargeForm form,
        HttpContext http,
        BrowserRegister registers,
        BrowserCharge charge,
        CancellationToken ct
    )
    {
        var received =
            Money.TryParse(form.Received, out var typed) && typed % Money.Pesewa == 0
                ? typed
                : throw new RuleException("TENDER_INVALID", "Enter the amount received, like 200 or 45.50.");
        var payment =
            form.Method == TenderKinds.Card
                ? new Payment(
                    TenderKinds.Card,
                    received,
                    form.ApprovalCode?.Trim(),
                    string.IsNullOrWhiteSpace(form.Last4) ? null : form.Last4.Trim()
                )
                : new Payment(form.Method, received);
        var cashier = await registers.CashierAsync(http, WebUser.Of(http), ct);
        var saleId = await charge.ChargeAsync(cashier, form.BasketId, form.Revision, [payment], ct);
        return Results.Redirect($"/sales/{saleId}?new=true");
    }
}
