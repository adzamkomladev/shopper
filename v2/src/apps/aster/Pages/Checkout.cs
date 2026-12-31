using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Catalogue;
using Shopper.Application.Checkout;
using Shopper.Application.Customers;
using Shopper.Application.Payments;
using Shopper.Application.Registers;
using Shopper.Apps.Aster.Live;
using Shopper.Apps.Aster.Setup;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Pages;

/// <param name="Momo">They may take mobile money, and the shop has it set up.</param>
public readonly record struct CheckoutRights(
    bool Momo,
    bool FindCustomers,
    bool AddCustomers,
    bool Discount,
    List<Manager>? PriceManagers
);

public sealed record CheckoutPage(
    RegisterView? Register,
    IReadOnlyList<BranchChoice> Branches,
    [property: InertiaPropType(typeof(BasketView))] InertiaProp? Basket,
    string Find,
    [property: InertiaPropType(typeof(List<ProductRow>))] InertiaProp Matches,
    string Who,
    [property: InertiaPropType(typeof(List<CustomerRow>))] InertiaProp People,
    [property: InertiaPropType(typeof(List<HeldBasket>))] InertiaProp Held,
    CheckoutRights May
) : IInertiaPage
{
    public static string Component => "checkout";

    internal static async Task<IResult> Handle(
        string? find,
        string? who,
        HttpContext http,
        BrowserRegister registers,
        MomoGateways gateways,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var user = WebUser.Of(http);
        if (await registers.ScopeAsync(http, user, ct) is not { } register)
            return Render(
                new CheckoutPage(
                    null,
                    user.Permissions.Contains(Permissions.EnrollDevice)
                        ? await BranchChoice.AllAsync(source, user.OrgId, user.Branches, ct)
                        : [],
                    null,
                    "",
                    Prop(() => new List<ProductRow>()),
                    "",
                    Prop(() => new List<CustomerRow>()),
                    Prop(() => new List<HeldBasket>()),
                    default
                )
            );
        var cashier = await registers.CashierAsync(http, user, ct);
        List<Manager>? managers = null;
        bool momo;
        await using (var db = await source.OpenConnectionAsync(ct))
        {
            if (!user.Permissions.Contains(Permissions.OverridePrice))
                managers = await ManagerPins.ListAsync(db, cashier, Permissions.OverridePrice, ct);
            momo = user.Permissions.Contains(Permissions.TakeMomo) && await gateways.AvailableAsync(db, user.OrgId, ct);
        }
        return Render(
            new CheckoutPage(
                await DescribeAsync(source, register, ct),
                [],
                // A price that changes, or a MoMo payment the customer approves, shows here before anyone charges.
                Prop(async ct =>
                    {
                        await using var db = await source.OpenConnectionAsync(ct);
                        var open = await OpenBasket.ReadAsync(db, cashier, ct);
                        var unused = user.Permissions.Contains(Permissions.TakeMomo)
                            ? await MomoPayments.UnusedAsync(db, cashier.Context(Build.Version), ct)
                            : [];
                        var twin = open.Customer is { } customer && await CustomerReader.HasTwinAsync(db, customer, ct);
                        var canEdit =
                            user.Permissions.Contains(Permissions.ReadCustomers)
                            && user.Permissions.Contains(Permissions.WriteCustomers);
                        return BasketView.Of(open, unused, twin, canEdit);
                    })
                    .Live(LiveEvents.Of(user.OrgId, Topics.Catalogue))
                    .Live(LiveEvents.Of(user.OrgId, Topics.Payments))
                    .Live(LiveEvents.Of(user.OrgId, Topics.Customers)),
                find ?? "",
                Prop(async ct =>
                {
                    if (string.IsNullOrWhiteSpace(find))
                        return [];
                    await using var db = await source.OpenConnectionAsync(ct);
                    return await ProductList.SearchAsync(db, user.OrgId, register.BranchId, find, 8, ct);
                }),
                who ?? "",
                Prop(async ct =>
                {
                    if (string.IsNullOrWhiteSpace(who) || !user.Permissions.Contains(Permissions.ReadCustomers))
                        return [];
                    await using var db = await source.OpenConnectionAsync(ct);
                    return await CustomerList.SearchAsync(db, user.OrgId, who, 6, true, ct);
                }),
                Prop(async ct =>
                {
                    await using var db = await source.OpenConnectionAsync(ct);
                    return await BrowserCounter.HeldAsync(db, cashier, ct);
                }),
                new CheckoutRights(
                    momo,
                    user.Permissions.Contains(Permissions.ReadCustomers),
                    user.Permissions.Contains(Permissions.WriteCustomers),
                    user.Permissions.Contains(Permissions.Discount),
                    managers
                )
            )
        );
    }

    internal static async Task<RegisterView?> DescribeAsync(NpgsqlDataSource source, RegisterScope register, CancellationToken ct)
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
}
