using System.Text.Json.Serialization;
using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Storage;

/// <summary>v1's small JSON columns. Older rows leave out what they do not use.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    Converters = [typeof(IsoTime)],
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
)]
[JsonSerializable(typeof(DraftLabel))]
[JsonSerializable(typeof(RegisterSetting))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(List<ReceiptBlock>))]
internal sealed partial class LocalJson : JsonSerializerContext;

/// <summary>The names a shop gave this till in v1's settings. They print on its receipts.</summary>
internal sealed record RegisterSetting(string? StoreName = null, string? RegisterName = null);
