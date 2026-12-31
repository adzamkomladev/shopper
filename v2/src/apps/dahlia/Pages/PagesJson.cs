using System.Text.Json.Serialization;
using Shopper.Application.Platform;

namespace Shopper.Apps.Dahlia.Pages;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(OperatorPage))]
[JsonSerializable(typeof(ReleaseForm))]
[JsonSerializable(typeof(ReviewForm))]
[JsonSerializable(typeof(RelayForm))]
internal sealed partial class PagesJson : JsonSerializerContext;
