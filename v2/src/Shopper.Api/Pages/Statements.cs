using Shopper.Api.Setup;
using Shopper.Application.Reports;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;

namespace Shopper.Api.Pages;

public sealed record StatementPage(StatementDocument Statement) : IInertiaPage
{
    public static string Component => "statement";
}

internal static class StatementRoutes
{
    internal static void MapStatements(this RouteGroupBuilder pages)
    {
        pages.MapGet("/customers/{id:guid}/statements", StatementLinksPage.Handle).Needs(Permissions.ManageCustomers);
        pages.MapPost("/customers/{id:guid}/statements", IssueAsync).Needs(Permissions.ManageCustomers);
        pages.MapPost("/customers/{id:guid}/statements/{link:guid}/revoke", RevokeAsync).Needs(Permissions.ManageCustomers);
        pages.MapGet("/statement/{token}", ShowAsync);
        pages.MapGet("/api/public/statements/{token}", ReadAsync);
        pages.MapGet("/api/public/statements/{token}/pdf", PrintAsync);
    }

    private static async Task<IResult> IssueAsync(
        Guid id,
        StatementPeriod period,
        HttpContext http,
        Statements links,
        CancellationToken ct
    )
    {
        var staff = WebUser.Of(http);
        if (staff.Branches.Length != 0)
            return Results.Forbid();
        var token = await links.IssueAsync(staff.Context(), id, period, ct);
        return Back($"/customers/{id}/statements").WithFlash("statement", $"/statement/{token}");
    }

    private static async Task<IResult> RevokeAsync(Guid id, Guid link, HttpContext http, Statements links, CancellationToken ct)
    {
        var staff = WebUser.Of(http);
        if (staff.Branches.Length != 0)
            return Results.Forbid();
        await links.RevokeAsync(staff.Context(), id, link, ct);
        return Results.Redirect($"/customers/{id}/statements");
    }

    private static async Task<IResult> ShowAsync(string token, Statements links, CancellationToken ct) =>
        await links.OpenAsync(token, Build.Version, ct) is { } document
            ? Render(new StatementPage(document))
            : Results.NotFound();

    private static async Task<IResult> ReadAsync(string token, Statements links, CancellationToken ct) =>
        await links.OpenAsync(token, Build.Version, ct) is { } document
            ? Results.Json(document, PagesJson.Default.StatementDocument)
            : Results.NotFound();

    private static async Task<IResult> PrintAsync(string token, Statements links, CancellationToken ct)
    {
        var doc = await links.OpenAsync(token, Build.Version, ct);
        if (doc is null)
            return Results.NotFound();
        var paper = new PdfPaper();
        paper.Line(doc.Shop.Name, true);
        paper.Line("ACCOUNT STATEMENT  GHS");
        paper.Line(doc.Customer.Name, true);
        paper.Line($"{doc.Period.From:yyyy-MM-dd} to {doc.Period.To:yyyy-MM-dd}");
        paper.Rule();
        paper.Amount("Opening balance", doc.Opening);
        foreach (var entry in doc.Entries)
        {
            paper.Amount($"{entry.OccurredAt:yyyy-MM-dd}  {entry.Kind} {entry.Method}", entry.Amount);
            paper.Amount("  Balance", entry.Balance);
        }
        paper.Rule();
        paper.Amount("Closing balance", doc.Closing, true);
        return Results.File(paper.Finish(), "application/pdf", $"statement-{doc.Period.From:yyyy-MM-dd}.pdf");
    }
}
