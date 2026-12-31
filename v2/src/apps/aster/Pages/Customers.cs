using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Customers;
using Shopper.Apps.Aster.Live;
using Shopper.Apps.Aster.Setup;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Customers;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Pages;

public sealed record CustomerRights(bool Edit, bool Manage, bool ShopWide)
{
    public bool Statements => Manage && ShopWide;
}

public sealed record CustomersPage(
    string Search,
    [property: InertiaPropType(typeof(List<CustomerRow>))] InertiaProp Customers,
    [property: InertiaPropType(typeof(CustomerFile))] InertiaProp Selected,
    [property: InertiaPropType(typeof(LoyaltySettings))] InertiaProp Loyalty,
    CustomerRights May
) : IInertiaPage
{
    public static string Component => "customers";

    /// <summary>The open customer is in the address, so a colleague can be sent straight to them.</summary>
    public static IResult Handle(string? search, Guid? customer, HttpContext http, NpgsqlDataSource source)
    {
        var user = WebUser.Of(http);
        var changed = LiveEvents.Of(user.OrgId, Topics.Customers);
        return Render(
            new CustomersPage(
                search ?? "",
                Prop(async ct =>
                    {
                        await using var db = await source.OpenConnectionAsync(ct);
                        return await CustomerList.SearchAsync(db, user.OrgId, search, CustomerList.PageSize, false, ct);
                    })
                    .Live(changed),
                Prop(async ct =>
                    {
                        if (customer is not { } id)
                            return null;
                        await using var db = await source.OpenConnectionAsync(ct);
                        return await CustomerList.OpenAsync(db, user.OrgId, user.Branches, id, ct);
                    })
                    .Live(changed),
                Prop(async ct =>
                {
                    await using var db = await source.OpenConnectionAsync(ct);
                    return await LoyaltySettings.ReadAsync(db, user.OrgId, ct);
                }),
                new CustomerRights(
                    user.Permissions.Contains(Permissions.WriteCustomers),
                    user.Permissions.Contains(Permissions.ManageCustomers),
                    user.Branches.Length == 0
                )
            )
        );
    }
}

/// <param name="Id">Chosen by the page, so a form sent twice adds one customer.</param>
public sealed record CustomerForm(Guid Id, string? Name, string? Phone, string? Kind, string? BusinessName, string? Tin)
{
    public CustomerFields Fields => new(Name ?? "", Phone ?? "", Kind ?? CustomerKinds.Individual, BusinessName, Tin);
}

public sealed record LimitForm(string? Limit, bool SawIdentity);

public sealed record AccountPaymentForm(Guid Id, string? Amount, string? Method, string? Reference);

public sealed record LoyaltyForm(bool Enabled, string? Earn, string? PointValue, int ExpiryDays);

internal static class CustomerRoutes
{
    public static void MapCustomers(this IEndpointRouteBuilder pages)
    {
        pages.MapGet("/customers", CustomersPage.Handle).Needs(Permissions.ReadCustomers).WithName("customers");
        pages.MapPost("/customers", AddAsync).Needs(Permissions.WriteCustomers).WithName("customers.add");
        pages.MapPut("/customers/{id:guid}", EditAsync).Needs(Permissions.WriteCustomers).WithName("customers.edit");
        pages
            .MapPost("/customers/{id:guid}/archive", ArchiveAsync)
            .Needs(Permissions.ManageCustomers)
            .WithName("customers.archive");
        pages
            .MapPost("/customers/{id:guid}/restore", RestoreAsync)
            .Needs(Permissions.ManageCustomers)
            .WithName("customers.restore");
        pages.MapPost("/customers/{id:guid}/limit", LimitAsync).Needs(Permissions.ManageCustomers).WithName("customers.limit");
        pages.MapPost("/customers/{id:guid}/payments", PayAsync).Needs(Permissions.ManageCustomers).WithName("customers.pay");
        pages.MapPost("/customers/points", LoyaltyAsync).Needs(Permissions.ManageCustomers).WithName("customers.points");
    }

    private static async Task<IResult> AddAsync(
        CustomerForm form,
        HttpContext http,
        CustomerCommands customers,
        CancellationToken ct
    ) =>
        Results.Redirect(
            $"/customers?customer={await customers.CreateAsync(WebUser.Of(http).Context(), form.Id, form.Fields, ct)}"
        );

    private static async Task<IResult> EditAsync(
        Guid id,
        CustomerForm form,
        HttpContext http,
        CustomerCommands customers,
        CancellationToken ct
    )
    {
        await customers.UpdateAsync(WebUser.Of(http).Context(), id, form.Fields, ct);
        return Open(id);
    }

    private static async Task<IResult> ArchiveAsync(Guid id, HttpContext http, CustomerCommands customers, CancellationToken ct)
    {
        await customers.ArchiveAsync(WebUser.Of(http).Context(), id, ct);
        return Open(id);
    }

    private static async Task<IResult> RestoreAsync(Guid id, HttpContext http, CustomerCommands customers, CancellationToken ct)
    {
        await customers.RestoreAsync(WebUser.Of(http).Context(), id, ct);
        return Open(id);
    }

    private static async Task<IResult> LimitAsync(
        Guid id,
        LimitForm form,
        HttpContext http,
        CreditLimits limits,
        CancellationToken ct
    )
    {
        await limits.SetAsync(WebUser.Of(http).Context(), id, Amount(form.Limit), form.SawIdentity, ct);
        return Open(id);
    }

    private static async Task<IResult> PayAsync(
        Guid id,
        AccountPaymentForm form,
        HttpContext http,
        AccountPayments payments,
        BrowserRegister registers,
        CancellationToken ct
    )
    {
        var user = WebUser.Of(http);
        // At a register the money goes into its drawer, so into its shift. Anywhere else it is the back office's.
        var atRegister = user.Permissions.Contains(Permissions.Sell) && await registers.ScopeAsync(http, user, ct) is not null;
        var cashier = atRegister ? await registers.CashierAsync(http, user, ct) : null;
        await payments.RecordAsync(
            cashier?.Context(Build.Version) ?? user.Context(),
            form.Id,
            id,
            form.Method ?? "",
            Amount(form.Amount),
            form.Reference,
            ct,
            cashier
        );
        return Open(id);
    }

    private static async Task<IResult> LoyaltyAsync(
        LoyaltyForm form,
        HttpContext http,
        LoyaltyProgramme programme,
        CancellationToken ct
    )
    {
        // "1.5" percent is 150 basis points: the money parser reads it as 15,000, a hundred times that.
        var settings = new LoyaltySettings(
            form.Enabled,
            (int)Math.Min(Amount(form.Earn) / 100, int.MaxValue),
            Amount(form.PointValue),
            form.ExpiryDays
        );
        await programme.SetAsync(WebUser.Of(http).Context(), settings, ct);
        return Back("/customers");
    }

    private static IResult Open(Guid id) => Back($"/customers?customer={id}");

    private static long Amount(string? typed) =>
        Money.TryParse(typed, out var amount)
            ? amount
            : throw new RuleException("AMOUNT_INVALID", "Enter an amount like 50 or 12.50.");
}
