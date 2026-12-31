using System.Text.Json.Serialization;
using Shopper.Desktop.Registers;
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
[JsonSerializable(typeof(RegisterSettings))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(List<ReceiptBlock>))]
internal sealed partial class LocalJson : JsonSerializerContext;
