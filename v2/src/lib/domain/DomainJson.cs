using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Shopper.Domain.Catalogue;
using Shopper.Domain.Customers;
using Shopper.Domain.Receipts;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Domain.Shifts;
using Shopper.Domain.Stock;

namespace Shopper.Domain;

/// <summary>The stored and synced JSON shapes, source-generated: a published binary has no reflection serializer.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    Converters = [typeof(IsoTime)],
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(StockDocument))]
[JsonSerializable(typeof(ShiftClosedEvent))]
[JsonSerializable(typeof(StoredCount))]
[JsonSerializable(typeof(SaleEvent))]
[JsonSerializable(typeof(RefundEvent))]
[JsonSerializable(typeof(Customer))]
[JsonSerializable(typeof(CustomerFields))]
[JsonSerializable(typeof(ReceiptDocument))]
[JsonSerializable(typeof(Product))]
[JsonSerializable(typeof(Price))]
[JsonSerializable(typeof(TaxRule))]
[JsonSerializable(typeof(OrgSettings))]
[JsonSerializable(typeof(LabelMapping))]
[JsonSerializable(typeof(IReadOnlyList<ReceiptBlock>))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(IReadOnlyList<DraftLine>))]
[JsonSerializable(typeof(IReadOnlyList<SaleTender>))]
[JsonSerializable(typeof(JsonNode))]
public sealed partial class DomainJson : JsonSerializerContext;
