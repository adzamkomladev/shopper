using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Checkout;
using Shopper.Application.Refunds;
using Shopper.Apps.Aster.Setup;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;

namespace Shopper.Apps.Aster.Pages;

public sealed record ApprovalsPage(List<WaitingApproval> Waiting) : IInertiaPage
{
    public static string Component => "approvals";

    internal static async Task<IResult> Handle(HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        var user = WebUser.Of(http);
        await using var db = await source.OpenConnectionAsync(ct);
        var rows = await ApprovalInbox.WaitingAsync(db, user.Context(), ct);
        return Render(new ApprovalsPage(rows));
    }
}

internal static class ApprovalPages
{
    public static void MapApprovalPages(this IEndpointRouteBuilder pages)
    {
        var manager = pages.MapGroup("/manage/approvals").RequireAuthorization();
        manager.MapGet("", ApprovalsPage.Handle).WithName("approvals");
        manager.MapPost("/{id:guid}", DecideAsync).WithName("approvals.decide");
        pages.MapPost("/refunds/approval", AskAsync).Needs(Permissions.RequestRefund).WithName("refunds.approval");
    }

    private static async Task<IResult> DecideAsync(
        Guid id,
        ApprovalAnswer form,
        HttpContext http,
        ApprovalRequests approvals,
        CancellationToken ct
    )
    {
        await approvals.DecideAsync(WebUser.Of(http).Context(), id, form, ct);
        return Results.Redirect("/manage/approvals");
    }

    private static async Task<IResult> AskAsync(
        RefundForm form,
        HttpContext http,
        BrowserRegister registers,
        ApprovalRequests approvals,
        BrowserRefunds refunds,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var cashier = await registers.CashierAsync(http, WebUser.Of(http), ct);
        await using var db = await source.OpenConnectionAsync(ct);
        var sold = await RefundLookup.ByIdAsync(db, cashier.OrgId, cashier.Register.StoreId, form.SaleId, ct)
            ?? throw new RuleException("NOT_FOUND", "This store has no such sale.");
        await db.CloseAsync();
        var order = form.Order;
        var quote = await refunds.PreviewAsync(cashier, sold, order, ct);
        var ask = new ApprovalAsk(
            "refund",
            quote.Totals.Gross,
            order.Reason,
            sold.Sale.Id,
            sold.Sale.ReceiptNumber,
            form.Id,
            ReturnGoods.Of(quote)
        );
        var result = await approvals.RequestAsync(cashier.Context(Build.Version), ask, ct);
        var page = Back("/refunds").WithFlash("decision", result.Status);
        return result.DeclineReason is { } why ? page.WithFlash("declineReason", why) : page;
    }
}
