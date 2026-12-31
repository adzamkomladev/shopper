using System.Text.Json.Serialization;
using Shopper.Api.Setup;
using Shopper.Application.Access;
using Shopper.Application.Billing;
using Shopper.Application.Catalogue;
using Shopper.Application.Checkout;
using Shopper.Application.Customers;
using Shopper.Application.Orders;
using Shopper.Application.Platform;
using Shopper.Application.Registers;
using Shopper.Application.Reports;
using Shopper.Application.Store;
using Shopper.Domain.Access;

namespace Shopper.Api.Pages;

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

internal static class PagesSetup
{
    public static void AddPages(this IServiceCollection services)
    {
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
            o.Vite.PageModule = page => $"src/pages/{page}.tsx";
            o.TypeScript.OutputPath = "../Shopper.Web/types/inertia.d.ts";
            o.TypeScript.RoutesOutputPath = "../Shopper.Web/types/routes.ts";
            o.TypeScript.AddGeneratedPages();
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

    public static void MapPages(this WebApplication app)
    {
        var pages = app.MapGroup("").AddEndpointFilter(PageFilters.ShowRefusal);
        pages.MapSignIn();
        pages.MapSignup();
        pages.MapInvitations();
        pages.MapOperators();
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
        pages.MapShop();
        pages
            .MapPost("/reconciliation/settlements/refresh", Reconciliation.RefreshAsync)
            .Needs(Permissions.Reconcile)
            .WithName("settlements.refresh");
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SignInPage))]
[JsonSerializable(typeof(ProductsPage))]
[JsonSerializable(typeof(InvitationPage))]
[JsonSerializable(typeof(JoinForm))]
[JsonSerializable(typeof(ManagementPage))]
[JsonSerializable(typeof(Shopper.Contracts.DeskView))]
[JsonSerializable(typeof(CheckoutPage))]
[JsonSerializable(typeof(SalesPage))]
[JsonSerializable(typeof(SalePage))]
[JsonSerializable(typeof(ShiftsPage))]
[JsonSerializable(typeof(ShiftPage))]
[JsonSerializable(typeof(OpenShiftForm))]
[JsonSerializable(typeof(MoveForm))]
[JsonSerializable(typeof(CountForm))]
[JsonSerializable(typeof(CloseShiftForm))]
[JsonSerializable(typeof(TillsPage))]
[JsonSerializable(typeof(CustomersPage))]
[JsonSerializable(typeof(List<CustomerRow>))]
[JsonSerializable(typeof(CustomerFile))]
[JsonSerializable(typeof(LoyaltySettings))]
[JsonSerializable(typeof(CustomerForm))]
[JsonSerializable(typeof(LimitForm))]
[JsonSerializable(typeof(AccountPaymentForm))]
[JsonSerializable(typeof(LoyaltyForm))]
[JsonSerializable(typeof(ShopPage))]
[JsonSerializable(typeof(ShopLoginPage))]
[JsonSerializable(typeof(ShopAccountPage))]
[JsonSerializable(typeof(ShopReceiptPage))]
[JsonSerializable(typeof(PhoneForm))]
[JsonSerializable(typeof(VerifyForm))]
[JsonSerializable(typeof(AddressForm))]
[JsonSerializable(typeof(ProfileForm))]
[JsonSerializable(typeof(ShopProductPage))]
[JsonSerializable(typeof(ShopCartPage))]
[JsonSerializable(typeof(ShopCheckoutPage))]
[JsonSerializable(typeof(ShopOrderPage))]
[JsonSerializable(typeof(ShopLineForm))]
[JsonSerializable(typeof(ShopQuantityForm))]
[JsonSerializable(typeof(ShopCancelForm))]
[JsonSerializable(typeof(PayOrder))]
[JsonSerializable(typeof(OrderCode))]
[JsonSerializable(typeof(OrderReviewForm))]
[JsonSerializable(typeof(OrderRequest))]
[JsonSerializable(typeof(Viewer))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(Guid?))]
[JsonSerializable(typeof(List<ProductRow>))]
[JsonSerializable(typeof(List<PriceChange>))]
[JsonSerializable(typeof(RegisterView))]
[JsonSerializable(typeof(IReadOnlyList<BranchChoice>))]
[JsonSerializable(typeof(BasketView))]
[JsonSerializable(typeof(List<HeldBasket>))]
[JsonSerializable(typeof(AttachForm))]
[JsonSerializable(typeof(HoldForm))]
[JsonSerializable(typeof(MomoCodeForm))]
[JsonSerializable(typeof(ApprovalsPage))]
[JsonSerializable(typeof(PaymentsPage))]
[JsonSerializable(typeof(RecordRefundForm))]
[JsonSerializable(typeof(RefundsPage))]
[JsonSerializable(typeof(RefundQuote))]
[JsonSerializable(typeof(RefundForm))]
[JsonSerializable(typeof(StatementSettings))]
[JsonSerializable(typeof(StatementPeriod))]
[JsonSerializable(typeof(StatementLinksPage))]
[JsonSerializable(typeof(StatementPage))]
[JsonSerializable(typeof(StatementDocument))]
[JsonSerializable(typeof(StoreDayForm))]
[JsonSerializable(typeof(ScheduleResult))]
[JsonSerializable(typeof(SettlementForm))]
[JsonSerializable(typeof(SettlementStarted))]
[JsonSerializable(typeof(List<SaleRow>))]
[JsonSerializable(typeof(DayTotals))]
[JsonSerializable(typeof(OperatorPage))]
[JsonSerializable(typeof(ReleaseForm))]
[JsonSerializable(typeof(ReviewForm))]
[JsonSerializable(typeof(RelayForm))]
[JsonSerializable(typeof(LicencePage))]
[JsonSerializable(typeof(BoxOptions))]
[JsonSerializable(typeof(ActivationForm))]
[JsonSerializable(typeof(SignupPage))]
[JsonSerializable(typeof(SentPage))]
[JsonSerializable(typeof(FinishPage))]
[JsonSerializable(typeof(Shopper.Application.Verification.SignupForm))]
[JsonSerializable(typeof(FinishForm))]
[JsonSerializable(typeof(SignInForm))]
[JsonSerializable(typeof(PriceForm))]
[JsonSerializable(typeof(RegisterForm))]
[JsonSerializable(typeof(AddLineForm))]
[JsonSerializable(typeof(QuantityForm))]
[JsonSerializable(typeof(LinePriceForm))]
[JsonSerializable(typeof(ChargeForm))]
[JsonSerializable(typeof(List<RegisterRow>))]
[JsonSerializable(typeof(TillCodeForm))]
[JsonSerializable(typeof(TillCode))]
internal sealed partial class PagesJson : JsonSerializerContext;
