using Shopper.Application.Checkout;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Shifts;

namespace Shopper.Apps.Aster.Pages;

public sealed record OpenShiftForm(string? Float);

/// <param name="Id">Made once by the page, so pressing twice records one movement.</param>
public sealed record MoveForm(Guid Id, Guid ShiftId, string? Kind, string? Amount, string? Reason);

/// <param name="Counts">How many of each note and coin, by its value.</param>
public sealed record CountForm(Guid ShiftId, Dictionary<string, int>? Counts, string? Card, string? Momo);

public sealed record CloseShiftForm(Guid ShiftId, Guid? ManagerId, string? Pin);

internal static class ShiftRoutes
{
    public static void MapShifts(this IEndpointRouteBuilder pages)
    {
        pages.MapGet("/shifts", ShiftsPage.Handle).Needs(Permissions.OpenShift).WithName("shifts");
        pages.MapGet("/shifts/{id:guid}", ShiftPage.Handle).Needs(Permissions.OpenShift).WithName("shifts.show");
        pages.MapPost("/shifts", OpenAsync).Needs(Permissions.OpenShift).WithName("shifts.open");
        pages.MapPost("/shifts/moves", MoveAsync).Needs(Permissions.OpenShift).WithName("shifts.move");
        pages.MapPost("/shifts/count", CountAsync).Needs(Permissions.OpenShift).WithName("shifts.count");
        pages.MapPost("/shifts/close", CloseAsync).Needs(Permissions.OpenShift).WithName("shifts.close");
    }

    private static async Task<IResult> OpenAsync(
        OpenShiftForm form,
        HttpContext http,
        BrowserRegister registers,
        BrowserShifts shifts,
        CancellationToken ct
    )
    {
        await shifts.OpenAsync(await registers.CashierAsync(http, WebUser.Of(http), ct), Amount(form.Float), ct);
        return Results.Redirect("/checkout");
    }

    private static async Task<IResult> MoveAsync(
        MoveForm form,
        HttpContext http,
        BrowserRegister registers,
        BrowserShifts shifts,
        CancellationToken ct
    )
    {
        var amount = form.Kind == ShiftMove.NoSale ? 0 : Amount(form.Amount);
        var move = new ShiftMove(form.Id, form.ShiftId, form.Kind ?? "", amount, form.Reason);
        await shifts.MoveAsync(await registers.CashierAsync(http, WebUser.Of(http), ct), move, ct);
        return Results.Redirect("/shifts");
    }

    private static async Task<IResult> CountAsync(
        CountForm form,
        HttpContext http,
        BrowserRegister registers,
        BrowserShiftClose closing,
        CancellationToken ct
    )
    {
        var tally = new DrawerTally(form.Counts ?? [], Terminal(form.Card), Terminal(form.Momo));
        var cashier = await registers.CashierAsync(http, WebUser.Of(http), ct);
        var closed = await closing.CountAsync(cashier, form.ShiftId, tally, ct);
        return AfterCount(http, closed);
    }

    private static async Task<IResult> CloseAsync(
        CloseShiftForm form,
        HttpContext http,
        BrowserRegister registers,
        BrowserShiftClose closing,
        CancellationToken ct
    )
    {
        var cashier = await registers.CashierAsync(http, WebUser.Of(http), ct);
        return AfterCount(http, await closing.CloseAsync(cashier, form.ShiftId, form.ManagerId, form.Pin, ct));
    }

    private static IResult AfterCount(HttpContext http, Guid? closed) =>
        Results.Redirect(closed is { } id && ShiftsPage.CanReadClosed(WebUser.Of(http)) ? $"/shifts/{id}" : "/shifts");

    private static long Terminal(string? typed) =>
        DrawerCount.TryTerminal(typed, out var amount)
            ? amount
            : throw new RuleException("AMOUNT_INVALID", "Use whole pesewas, like -12.50.");

    private static long Amount(string? typed) =>
        Money.TryParse(typed, out var amount)
            ? amount
            : throw new RuleException("AMOUNT_INVALID", "Enter an amount like 50 or 12.50.");
}
