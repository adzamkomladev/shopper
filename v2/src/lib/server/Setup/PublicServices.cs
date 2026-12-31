using Shopper.Application.Billing;
using Shopper.Application.Orders;
using Shopper.Application.Payments;
using Shopper.Application.Platform;
using Shopper.Application.Store;
using Shopper.Application.Verification;
using Shopper.Jobs;

namespace Shopper.Server.Setup;

internal static class PublicServices
{
    public static void AddPublicServices(this WebApplicationBuilder builder, HostRole role)
    {
        var config = builder.Configuration;
        var origin = config["SHOPPER_PUBLIC_ORIGIN"] is { Length: > 0 } url ? Endpoint(url) : null;
        var mail = config["SHOPPER_EMAIL_ADDRESS"] is { Length: > 0 } address
            ? Endpoint(address)
            : new Uri("https://api.resend.com/");
        var services = builder.Services;
        services.AddSingleton(
            new PublicSite(origin, config["SHOPPER_LINK_SECRET"], mail, config["SHOPPER_EMAIL_KEY"], config["SHOPPER_EMAIL_FROM"])
            {
                Hosted = role != HostRole.Box || origin is not null,
                Storefront = config["SHOPPER_STOREFRONT_ORIGIN"] is { Length: > 0 } shop ? Endpoint(shop) : origin,
            }
        );
        if (
            config["SHOPPER_HUBTEL_CLIENT_ID"] is { Length: > 0 } client
            && config["SHOPPER_HUBTEL_CLIENT_SECRET"] is { Length: > 0 } secret
            && config["SHOPPER_HUBTEL_MERCHANT_ACCOUNT"] is { Length: > 0 } account
            && config["SHOPPER_HUBTEL_CALLBACK_URL"] is { Length: > 0 } callback
        )
        {
            var callbackUrl = Endpoint(callback, true);
            var receive = Endpoint(config["SHOPPER_HUBTEL_ADDRESS"] ?? "https://rmp.hubtel.com/");
            var status = Endpoint(config["SHOPPER_HUBTEL_STATUS_ADDRESS"] ?? "https://api-txnstatus.hubtel.com/");
            services.AddSingleton(_ => new Hubtel(client, secret, account, callbackUrl, receive, status));
        }
        services.AddSingleton<PublicMail>();
        var sms = config["SHOPPER_SMS_ADDRESS"] is { Length: > 0 } host ? Endpoint(host) : new Uri("https://sms.arkesel.com/");
        services.AddSingleton(new TextService(sms, config["SHOPPER_SMS_FROM"], config["SHOPPER_SMS_KEY"]));
        services.AddSingleton<Sms>();
        services.AddSingleton<ShopLogin>();
        services.AddSingleton<ShopChallenge>();
        services.AddSingleton<ProfileEdits>();
        services.AddSingleton<Registration>();
        services.AddSingleton<Invitations>();
        services.AddSingleton(new PlatformOffice(Guid.TryParse(config["SHOPPER_PLATFORM_ORG"], out var id) ? id : Guid.Empty));
        services.AddSingleton<ConsoleAccess>();
        services.AddSingleton<BusinessReviews>();
        services.AddSingleton<Relays>();
        services.AddSingleton<Tenants>();
        services.AddSingleton<Queues>();
        services.AddSingleton(_ => new LicenceIssuer(config["SHOPPER_LICENCE_SIGNING_KEY"]));
        services.AddSingleton<LicenceSales>();
        services.AddSingleton<BillingCheckout>();
        services.AddSingleton<OrderCheckout>();
        services.AddSingleton<Reviews>();
        services.AddSingleton<Activations>();
    }

    internal static Uri Endpoint(string input, bool allowPath = false)
    {
        var url = new Uri(input, UriKind.Absolute);
        if (
            (url.Scheme != "https" && !(url.IsLoopback && url.Scheme == "http"))
            || url.UserInfo.Length != 0
            || (!allowPath && url.PathAndQuery != "/")
            || url.Fragment.Length != 0
        )
            throw new InvalidOperationException("Set a public HTTPS origin without a path. Local testing accepts loopback HTTP.");
        return url;
    }
}
