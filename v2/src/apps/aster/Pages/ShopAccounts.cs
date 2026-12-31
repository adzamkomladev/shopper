using Npgsql;
using Shopper.Application.Assets;
using Shopper.Application.Store;
using Shopper.Domain.Receipts;
using Shopper.Server.Pages;
using Shopper.Server.Setup;

namespace Shopper.Apps.Aster.Pages;

public sealed record ShopAccountPage(ShopHead Shop, ShopProfile Profile, PointHistory Loyalty, List<PurchaseRow> Receipts)
    : IInertiaPage
{
    public static string Component => "shop/account";
}

public sealed record ShopReceiptPage(ShopHead Shop, ReceiptDocument Receipt, bool Pdf, ReceiptStamp? Stamp) : IInertiaPage
{
    public static string Component => "shop/receipt";
}

internal static class ShopAccounts
{
    public static void MapAccounts(this RouteGroupBuilder group)
    {
        group.MapGet("/account", ShowAsync).WithName("shop.account");
        group.MapPost("/account", SaveAsync).WithName("shop.account.save");
        group.MapPost("/account/addresses", AddressAsync).WithName("shop.account.address");
        group.MapPost("/account/addresses/{id:guid}/remove", RemoveAsync).WithName("shop.account.remove");
        group.MapGet("/receipts/{id:guid}", ReadAsync).WithName("shop.receipt");
        group.MapGet("/receipts/{id:guid}/pdf", DownloadAsync).WithName("shop.receipt.pdf");
    }

    private static async Task<IResult> ShowAsync(string shop, HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var visit = await ShopVisit.OpenAsync(http, db, shop, null, ct);
        ShopRoutes.Private(http);
        if (visit.Member is not { } member)
            return Results.Redirect($"{visit.Address}/signin");
        var history = await Purchases.ForAsync(db, visit.OrgId, member, ct);
        return Render(
            new ShopAccountPage(
                visit.Shop,
                await ShopProfile.ReadAsync(db, visit.OrgId, member, ct),
                await history.PointsAsync(db, ct),
                await history.ListAsync(db, ct)
            )
        );
    }

    private static async Task<IResult> SaveAsync(
        string shop,
        ProfileForm form,
        HttpContext http,
        NpgsqlDataSource source,
        ProfileEdits edits,
        CancellationToken ct
    )
    {
        var visit = await ShopRoutes.VisitAsync(http, source, shop, ct);
        await edits.SaveAsync(new(visit.OrgId, Build.Version), visit.SignedIn, form, ct);
        return Results.Redirect($"{visit.Address}/account");
    }

    private static async Task<IResult> AddressAsync(
        string shop,
        AddressForm form,
        HttpContext http,
        NpgsqlDataSource source,
        ProfileEdits edits,
        CancellationToken ct
    )
    {
        var visit = await ShopRoutes.VisitAsync(http, source, shop, ct);
        await edits.AddressAsync(new(visit.OrgId, Build.Version), visit.SignedIn, form, ct);
        return Results.Redirect($"{visit.Address}/account");
    }

    private static async Task<IResult> RemoveAsync(
        string shop,
        Guid id,
        HttpContext http,
        NpgsqlDataSource source,
        ProfileEdits edits,
        CancellationToken ct
    )
    {
        var visit = await ShopRoutes.VisitAsync(http, source, shop, ct);
        await edits.RemoveAsync(new(visit.OrgId, Build.Version), visit.SignedIn, id, ct);
        return Results.Redirect($"{visit.Address}/account");
    }

    private static async Task<IResult> ReadAsync(
        string shop,
        Guid id,
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var visit = await ShopVisit.OpenAsync(http, db, shop, null, ct);
        ShopRoutes.Private(http);
        var history = await Purchases.ForAsync(db, visit.OrgId, visit.SignedIn, ct);
        var receipt = await history.ReceiptAsync(db, id, ct) ?? throw ShopVisit.Missing();
        var stamp = await ReceiptStamp.ReadAsync(db, visit.OrgId, id, receipt, ct);
        return Render(
            new ShopReceiptPage(visit.Shop, receipt, (await history.ListAsync(db, ct)).Any(r => r.Id == id && r.Pdf), stamp)
        );
    }

    private static async Task<IResult> DownloadAsync(
        string shop,
        Guid id,
        HttpContext http,
        NpgsqlDataSource source,
        ReceiptFiles files,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var visit = await ShopVisit.OpenAsync(http, db, shop, null, ct);
        ShopRoutes.Private(http);
        var history = await Purchases.ForAsync(db, visit.OrgId, visit.SignedIn, ct);
        if (await history.ReceiptAsync(db, id, ct) is null)
            throw ShopVisit.Missing();
        await db.CloseAsync();
        var copy = await files.ReadAsync(visit.OrgId, [], id, ct) ?? throw ShopVisit.Missing();
        return Results.File(copy, "application/pdf", "receipt.pdf");
    }
}
