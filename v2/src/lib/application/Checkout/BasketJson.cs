using System.Text.Json.Serialization;
using Shopper.Domain.Sales;

namespace Shopper.Application.Checkout;

/// <summary>How a browser register's basket is stored.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<DraftLine>))]
[JsonSerializable(typeof(List<SaleTender>))]
internal sealed partial class BasketJson : JsonSerializerContext;
