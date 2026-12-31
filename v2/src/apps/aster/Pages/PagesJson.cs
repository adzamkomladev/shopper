using System.Text.Json.Serialization;
using Shopper.Application.Orders;
using Shopper.Application.Store;

namespace Shopper.Apps.Aster.Pages;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LandingPage))]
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
internal sealed partial class PagesJson : JsonSerializerContext;
