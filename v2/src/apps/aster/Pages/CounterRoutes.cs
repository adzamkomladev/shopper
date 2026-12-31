using Shopper.Application.Checkout;
using Shopper.Application.Customers;
using Shopper.Application.Payments;
using Shopper.Domain.Access;

namespace Shopper.Apps.Aster.Pages;

public sealed record AttachForm(Guid? CustomerId);

public sealed record HoldForm(string? Name);

public sealed record MomoCodeForm(string? Reference, string? Code);

/// <summary>Whose sale it is, putting it aside, and the code a MoMo payer reads out.</summary>
internal static class CounterRoutes
{
    public static void MapCounter(this IEndpointRouteBuilder pages)
    {
        pages.MapPut("/checkout/customer", AttachAsync).Needs(Permissions.Sell).WithName("checkout.customer");
        pages.MapPost("/checkout/customer", AddAsync).Needs(Permissions.WriteCustomers).WithName("checkout.customer.add");
        pages
            .MapPut("/checkout/customer/{id:guid}", EditAsync)
            .Needs(Permissions.WriteCustomers)
            .WithName("checkout.customer.edit");
        pages.MapPost("/checkout/held", HoldAsync).Needs(Permissions.Sell).WithName("checkout.hold");
        pages.MapPost("/checkout/held/{id:guid}", RecallAsync).Needs(Permissions.Sell).WithName("checkout.recall");
        pages.MapPost("/checkout/momo/code", CodeAsync).Needs(Permissions.TakeMomo).WithName("checkout.momo.code");
    }

    private static async Task<IResult> AttachAsync(
        AttachForm form,
        HttpContext http,
        BrowserRegister registers,
        BrowserCounter counter,
        CancellationToken ct
    )
    {
        await counter.AttachAsync(await registers.CashierAsync(http, WebUser.Of(http), ct), form.CustomerId, ct);
        return Back("/checkout");
    }

    /// <summary>A new customer, straight onto the sale.</summary>
    private static async Task<IResult> AddAsync(
        CustomerForm form,
        HttpContext http,
        BrowserRegister registers,
        BrowserCounter counter,
        CustomerCommands customers,
        CancellationToken ct
    )
    {
        var user = WebUser.Of(http);
        var cashier = await registers.CashierAsync(http, user, ct);
        var id = await customers.CreateAsync(user.Context(), form.Id, form.Fields, ct);
        await counter.AttachAsync(cashier, id, ct);
        return Back("/checkout");
    }

    private static async Task<IResult> EditAsync(
        Guid id,
        CustomerForm form,
        HttpContext http,
        BrowserRegister registers,
        CustomerCommands customers,
        CancellationToken ct
    )
    {
        var user = WebUser.Of(http);
        await registers.CashierAsync(http, user, ct);
        await customers.UpdateAsync(user.Context(), id, form.Fields, ct);
        return Back("/checkout");
    }

    private static async Task<IResult> HoldAsync(
        HoldForm form,
        HttpContext http,
        BrowserRegister registers,
        BrowserCounter counter,
        CancellationToken ct
    )
    {
        await counter.HoldAsync(await registers.CashierAsync(http, WebUser.Of(http), ct), form.Name, ct);
        return Back("/checkout");
    }

    private static async Task<IResult> RecallAsync(
        Guid id,
        HttpContext http,
        BrowserRegister registers,
        BrowserCounter counter,
        CancellationToken ct
    )
    {
        await counter.RecallAsync(await registers.CashierAsync(http, WebUser.Of(http), ct), id, ct);
        return Back("/checkout");
    }

    private static async Task<IResult> CodeAsync(
        MomoCodeForm form,
        HttpContext http,
        BrowserRegister registers,
        MomoPayments momo,
        CancellationToken ct
    )
    {
        var cashier = await registers.CashierAsync(http, WebUser.Of(http), ct);
        await momo.SubmitCodeAsync(cashier.Context(Setup.Build.Version), form.Reference ?? "", form.Code?.Trim() ?? "", ct);
        return Back("/checkout");
    }
}
