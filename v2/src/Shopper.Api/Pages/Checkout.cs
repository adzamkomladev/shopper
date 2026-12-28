using Npgsql;
using Shopper.Api.Live;
using Shopper.Application.Access;
using Shopper.Application.Catalogue;
using Shopper.Application.Checkout;
using Shopper.Application.Registers;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Api.Pages;

public sealed record CheckoutPage(
    RegisterView? Register,
    IReadOnlyList<BranchChoice> Branches,
    [property: InertiaPropType(typeof(BasketView))] InertiaProp? Basket,
    string Find,
    [property: InertiaPropType(typeof(List<ProductRow>))] InertiaProp Matches
) : IInertiaPage
{
    public static string Component => "checkout";

    internal static async Task<IResult> Handle(
        string? find,
        HttpContext http,
        BrowserRegister registers,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var user = WebUser.Of(http);
        if (await registers.ScopeAsync(http, user, ct) is not { } register)
            return Render(
                new CheckoutPage(null, await BranchesAsync(source, user, ct), null, "", Prop(() => new List<ProductRow>()))
            );
        var cashier = await registers.CashierAsync(http, user, ct);
        var changed = LiveEvents.Of(user.OrgId, Topics.Catalogue);
        return Render(
            new CheckoutPage(
                await DescribeAsync(source, register, ct),
                [],
                // A price that changes while the basket is open shows here before anyone charges it.
                Prop(async ct =>
                    {
                        await using var db = await source.OpenConnectionAsync(ct);
                        var (basket, quote, rounding) = await Application.Checkout.Basket.ReadAsync(db, cashier, ct);
                        return BasketView.Of(basket, quote, rounding);
                    })
                    .Live(changed),
                find ?? "",
                Prop(async ct =>
                {
                    if (string.IsNullOrWhiteSpace(find))
                        return [];
                    await using var db = await source.OpenConnectionAsync(ct);
                    return await ProductList.SearchAsync(db, user.OrgId, register.BranchId, find, 8, ct);
                })
            )
        );
    }

    private static async Task<RegisterView?> DescribeAsync(NpgsqlDataSource source, RegisterScope register, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.FirstAsync(
            $"""
            SELECT d.name, b.name, b.code || '-' || d.code FROM device d
            JOIN branch b ON b.org_id = d.org_id AND b.id = d.branch_id
            WHERE d.org_id = {register.OrgId} AND d.id = {register.DeviceId}
            """,
            r => new RegisterView(r.GetString(0), r.GetString(1), r.GetString(2)),
            ct
        );
    }

    private static async Task<IReadOnlyList<BranchChoice>> BranchesAsync(
        NpgsqlDataSource source,
        WebUser user,
        CancellationToken ct
    )
    {
        if (!user.Permissions.Contains(Permissions.EnrollDevice))
            return [];
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.QueryAsync(
            $"SELECT id, name FROM branch WHERE org_id = {user.OrgId} ORDER BY name, id",
            r => new BranchChoice(r.GetGuid(0), r.GetString(1)),
            ct
        );
    }
}
