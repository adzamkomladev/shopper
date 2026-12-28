using System.Text.Json.Serialization;
using Shopper.Domain;

namespace Shopper.Contracts;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    Converters = [typeof(IsoTime)],
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(EnrollRequest))]
[JsonSerializable(typeof(EnrollResponse))]
[JsonSerializable(typeof(LoginRequest))]
[JsonSerializable(typeof(LoginResponse))]
[JsonSerializable(typeof(StaffResponse))]
[JsonSerializable(typeof(ShopResponse))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(HandshakeRequest))]
[JsonSerializable(typeof(HandshakeResponse))]
[JsonSerializable(typeof(PushRequest))]
[JsonSerializable(typeof(PushResponse))]
[JsonSerializable(typeof(PullResponse))]
[JsonSerializable(typeof(SnapshotResponse))]
[JsonSerializable(typeof(StoreSignal))]
[JsonSerializable(typeof(SetPriceRequest))]
[JsonSerializable(typeof(SetPriceResponse))]
public sealed partial class ContractsJson : JsonSerializerContext;
