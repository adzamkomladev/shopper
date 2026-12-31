using Shopper.Application.Checkout;
using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Apps.Aster.Pages;

public sealed record LinePriceForm(
    Guid BasketId,
    int Revision,
    Guid LineId,
    string? Amount,
    bool Discount,
    string? Reason,
    Guid? ManagerId,
    string? Pin
);

internal static class LinePrices
{
    internal static async Task<IResult> ApplyAsync(
        LinePriceForm form,
        HttpContext http,
        BrowserRegister registers,
        BrowserPricing pricing,
        CancellationToken ct
    )
    {
        if (!Money.TryParse(form.Amount, out var amount))
            throw new RuleException("AMOUNT_INVALID", "Enter an amount like 12.50.");
        var cashier = await registers.CashierAsync(http, WebUser.Of(http), ct);
        var edit = new LineAdjustment(form.LineId, amount, form.Discount ? null : form.Reason ?? "");
        await pricing.ApplyAsync(cashier, form.BasketId, form.Revision, edit, form.ManagerId, form.Pin, ct);
        return Results.Redirect("/checkout");
    }
}
