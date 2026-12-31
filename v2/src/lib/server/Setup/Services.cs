using System.Threading.RateLimiting;
using Inertia.Net.Live.SignalR;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Assets;
using Shopper.Application.Catalogue;
using Shopper.Application.Customers;
using Shopper.Application.Fiscal;
using Shopper.Application.Orders;
using Shopper.Application.Payments;
using Shopper.Application.Refunds;
using Shopper.Application.Registers;
using Shopper.Application.Sales;
using Shopper.Application.Setup;
using Shopper.Application.Shifts;
using Shopper.Application.Stock;
using Shopper.Application.Verification;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Jobs;
using Shopper.Persistence.Commands;
using Shopper.Server.Live;
using Shopper.Server.Pages;

namespace Shopper.Server.Setup;

public static class Services
{
    public const string SignInLimit = "sign-in";
    public const string OrderLimit = "shop-order";

    public static void AddShopper(
        this WebApplicationBuilder builder,
        string database,
        HostRole role,
        Shopper.Application.Billing.BoxLicence? licence = null
    )
    {
        var services = builder.Services;
        services.AddSingleton<Shopper.Application.Archives.ArchiveDownload>();
        services.AddSingleton<IReceiptObjects, ReceiptBucket>();
        services.AddSingleton<ReceiptFiles>();
        services.AddSingleton(s => new Shopper.Application.Reports.Statements(
            s.GetRequiredService<CommandRunner>(),
            builder.Configuration["SHOPPER_LINK_SECRET"]
        ));
        services.ConfigureHttpJsonOptions(o =>
        {
            var json = o.SerializerOptions;
            json.TypeInfoResolverChain.Insert(0, PagesJson.Default);
            json.TypeInfoResolverChain.Insert(1, ContractsJson.Default);
            json.TypeInfoResolverChain.Insert(2, DomainJson.Default);
            json.RespectNullableAnnotations = true;
            json.RespectRequiredConstructorParameters = true;
        });
        services.AddSingleton(_ => NpgsqlDataSource.Create(database));
        services.AddSingleton(s => new CommandRunner(
            s.GetRequiredService<NpgsqlDataSource>(),
            s.GetRequiredService<IJobOutbox>(),
            hosted: s.GetRequiredService<PublicSite>().Hosted,
            licence: licence is null ? null : licence.Read
        ));
        services.AddSingleton(new AppVersion(Build.Version));
        services.AddSingleton<Prices>();
        services.AddSingleton<Shopper.Application.Management.ManagementDesk>();
        services.AddSingleton<Enrollment>();
        services.AddSingleton<Relocation>();
        services.AddSingleton<ReceiptBlocks>();
        services.AddSingleton<CashierLogin>();
        services.AddSingleton<SaleAcceptance>();
        services.AddSingleton<StockAcceptance>();
        services.AddSingleton<ShiftAcceptance>();
        services.AddSingleton<SaleUpload>();
        services.AddSingleton<SessionGrants>();
        services.AddSingleton<OfflineSessions>();
        services.AddSingleton<RefundAcceptance>();
        services.AddSingleton<TillCustomers>();
        services.AddSingleton<CustomerCommands>();
        services.AddSingleton<CreditLimits>();
        services.AddSingleton<AccountHolds>();
        services.AddSingleton<AccountPayments>();
        services.AddSingleton<AccountUpkeep>();
        services.AddSingleton<LoyaltyProgramme>();
        services.AddSingleton<StorefrontOrders>();
        AddMomo(builder);
        AddFiscal(builder);
        services.AddSingleton<DemoShop>();
        services.AddSingleton<BrowserRegister>();
        services.AddSingleton(s => new WebSignIn(
            s.GetRequiredService<CommandRunner>(),
            s.GetRequiredService<NpgsqlDataSource>(),
            Build.Version
        ));
        services.AddCheckout();
        services.AddShopperJobs(database, role is HostRole.Box or HostRole.Worker);
        if (role == HostRole.Worker)
            services.AddLiveNotifications();
        if (role is HostRole.Box or HostRole.Live)
        {
            services.AddSingleton<ILivePublisher, LivePublisher>();
            AddLive(services);
            if (role == HostRole.Live)
                services.AddLiveRelay();
        }
        AddSecurity(builder);
        services.AddExceptionHandler<FailureLog>();
        builder.AddPublicServices(role);
    }

    private static void AddMomo(WebApplicationBuilder builder)
    {
        var settings = builder.Configuration;
        var address = settings["SHOPPER_PAYSTACK_ADDRESS"] is { Length: > 0 } other ? new Uri(other) : PaystackSettings.Live;
        string? Secret(string name) => settings[name] is { Length: > 0 } secret ? secret : null;
        builder.Services.AddSingleton(
            new PaystackSettings(Secret("SHOPPER_PAYSTACK_KEY"), Secret("SHOPPER_PAYSTACK_WEBHOOK_SECRET"), address)
        );
        builder.Services.AddSingleton<Paystack>();
        builder.Services.AddSingleton<IMomoProvider>(s => s.GetRequiredService<Paystack>());
        builder.Services.AddSingleton<Settlements>();
        builder.Services.AddSingleton<MomoPayments>();
        builder.Services.AddSingleton<MomoUpdates>();
        builder.Services.AddSingleton<MomoRefunds>();
        builder.Services.AddSingleton(MomoTimes.Real);
    }

    private static void AddFiscal(WebApplicationBuilder builder)
    {
        var settings = builder.Configuration;
        var address = settings["SHOPPER_SDC_URL"] is { Length: > 0 } url ? new Uri(url) : null;
        var key = settings["SHOPPER_SDC_KEY"] is { Length: > 0 } secret ? secret : null;
        builder.Services.AddSingleton(new SdcSettings(address, key));
        builder.Services.AddSingleton<Sdc>();
        builder.Services.AddSingleton<FiscalLane>();
    }

    private static void AddLive(IServiceCollection services)
    {
        services.AddSingleton<StoreListeners>();
        // Browsers subscribe through Inertia's hub, tills through their own: Rose or Violet serves both.
        services
            .AddInertiaLive()
            .AddSignalR(o =>
                o.Authorize((context, channel, _) => ValueTask.FromResult(channel.Name == LiveEvents.Shop(context.User)))
            );
        services
            .AddSignalR()
            .AddJsonProtocol(o => o.PayloadSerializerOptions.TypeInfoResolverChain.Insert(0, ContractsJson.Default));
    }

    private static void AddSecurity(WebApplicationBuilder builder)
    {
        var (services, keys) = (builder.Services, builder.Configuration["SHOPPER_KEYS"]);
        var protection = services.AddDataProtection().SetApplicationName("shopper");
        // Cookies are sealed with these keys. Keep the folder, or everyone signs in again after an update.
        if (keys is not null)
            protection.PersistKeysToFileSystem(new DirectoryInfo(keys));
        services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(o =>
            {
                o.Cookie.Name = "shopper";
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.ExpireTimeSpan = TimeSpan.FromHours(12);
                o.LoginPath = "/sign-in";
                o.UseInertiaRedirects();
            });
        services.AddAuthorization();
        services.AddAntiforgery(o =>
        {
            o.HeaderName = InertiaHeaders.XsrfToken;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        });
        // One password check takes 32 MB and most of a core on purpose; only a few may run at once.
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddConcurrencyLimiter(SignInLimit, l =>
            {
                l.PermitLimit = 4;
                l.QueueLimit = 32;
                l.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
            });
            // Anyone can place an unpaid order, and each one keeps stock from others for half an hour.
            o.AddPolicy(OrderLimit, http =>
                RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 20,
                    Window = TimeSpan.FromMinutes(1),
                })
            );
        });
    }
}
