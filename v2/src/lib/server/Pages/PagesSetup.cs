using Shopper.Domain.Access;
using Shopper.Server.Registers;
using Shopper.Server.Setup;

namespace Shopper.Server.Pages;

/// <summary>What every page knows about the person looking at it.</summary>
public sealed record Viewer(
    string Name,
    string Role,
    bool MaySell,
    bool MaySeeSales,
    bool MaySeeCustomers,
    bool MayRefund,
    bool MayEnroll,
    bool MayApprove,
    bool MayRunShifts,
    bool MayReconcile,
    bool MayManage
);

public static class PagesSetup
{
    public static void AddPages(this WebApplicationBuilder builder, Action<InertiaOptions>? configure = null)
    {
        var services = builder.Services;
        services.AddInertia(o =>
        {
            o.Share("viewer", http =>
                WebUser.Find(http) is { } user
                    ? new Viewer(
                        user.Who.Name,
                        user.Who.RoleName,
                        user.Permissions.Contains(Permissions.Sell),
                        user.Permissions.Contains(Permissions.ReadReports),
                        user.Permissions.Contains(Permissions.ReadCustomers),
                        user.Permissions.Contains(Permissions.RequestRefund),
                        user.Permissions.Contains(Permissions.EnrollDevice),
                        user.Permissions.Contains(Permissions.Discount) || user.Permissions.Contains(Permissions.ApproveRefund),
                        user.Permissions.Contains(Permissions.Sell) && user.Permissions.Contains(Permissions.OpenShift),
                        user.Permissions.Contains(Permissions.Reconcile),
                        Shopper.Application.Management.ManagementDesk.Available(user.Permissions, user.Branches)
                    )
                    : null
            );
            o.Share("version", Build.Version);
            o.Head.TitleTemplate = "{0} · Shopper";
            o.Vite.PageModule = page => $"ClientApp/pages/{page}.tsx";
            o.TypeScript.OutputPath = "types/inertia.d.ts";
            o.TypeScript.RoutesOutputPath = "types/routes.ts";
            if (configure is null)
                o.TypeScript.AddGeneratedPages();
            configure?.Invoke(o);
        });
        services.AddInertiaErrorPages(o =>
        {
            o.Component = "error";
            o.EnabledInDevelopment = true;
            // Shared props read the database, which may be why this page is showing.
            o.IncludeSharedProps = false;
            o.StatusCodes.Add(StatusCodes.Status429TooManyRequests);
        });
    }

    public static void MapStaff(this WebApplication app)
    {
        app.MapManagerApprovals();
        var pages = app.MapGroup("").AddEndpointFilter(PageFilters.ShowRefusal).WithInertiaSsr(SsrMode.Disabled);
        pages.MapSignIn();
        pages.MapSignup();
        pages.MapInvitations();

        pages.MapLicences();
        pages.MapProducts();
        pages.MapManagementPages();
        pages.MapCheckout();
        pages.MapSales();
        pages.MapRefunds();
        pages.MapApprovalPages();
        pages.MapPaymentPages();
        pages.MapShifts();
        pages.MapCustomers();
        pages.MapTills();
        pages.MapSchedules();
        pages.MapStatements();
        pages
            .MapPost("/reconciliation/settlements/refresh", Reconciliation.RefreshAsync)
            .Needs(Permissions.Reconcile)
            .WithName("settlements.refresh");
    }
}
