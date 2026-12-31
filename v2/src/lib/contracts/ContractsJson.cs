using System.Text.Json.Serialization;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Refunds;

namespace Shopper.Contracts;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    Converters = [typeof(IsoTime)],
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(System.Text.Json.JsonElement))]
[JsonSerializable(typeof(DeskView))]
[JsonSerializable(typeof(DeskEdit))]
[JsonSerializable(typeof(DeskLogin))]
[JsonSerializable(typeof(DeskCredentials))]
[JsonSerializable(typeof(DeskResult))]
[JsonSerializable(typeof(KybUpload))]
[JsonSerializable(typeof(KybGrant))]
[JsonSerializable(typeof(ReceiptFile))]
[JsonSerializable(typeof(ReceiptGrant))]
[JsonSerializable(typeof(ReceiptLink))]
[JsonSerializable(typeof(SessionUpload))]
[JsonSerializable(typeof(SessionReply))]
[JsonSerializable(typeof(StockUpload))]
[JsonSerializable(typeof(StockReply))]
[JsonSerializable(typeof(ShiftUpload))]
[JsonSerializable(typeof(ShiftReply))]
[JsonSerializable(typeof(RefundUpload))]
[JsonSerializable(typeof(RefundReply))]
[JsonSerializable(typeof(SoldSale))]
[JsonSerializable(typeof(MomoRequest))]
[JsonSerializable(typeof(MomoCode))]
[JsonSerializable(typeof(MomoView))]
[JsonSerializable(typeof(MomoList))]
[JsonSerializable(typeof(ApprovalAsk))]
[JsonSerializable(typeof(ApprovalAnswer))]
[JsonSerializable(typeof(ApprovalView))]
[JsonSerializable(typeof(ApprovalList))]
[JsonSerializable(typeof(ApproverList))]
[JsonSerializable(typeof(RelocateRequest))]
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
[JsonSerializable(typeof(SignaturesRequest))]
[JsonSerializable(typeof(SignaturesReply))]
[JsonSerializable(typeof(StoreSignal))]
[JsonSerializable(typeof(CustomerUpload))]
[JsonSerializable(typeof(CustomerReply))]
[JsonSerializable(typeof(AccountRequest))]
[JsonSerializable(typeof(AccountView))]
[JsonSerializable(typeof(HoldRequest))]
[JsonSerializable(typeof(ReleaseRequest))]
[JsonSerializable(typeof(HoldReply))]
[JsonSerializable(typeof(AccountPaymentUpload))]
[JsonSerializable(typeof(AccountPaymentReply))]
[JsonSerializable(typeof(SetPriceRequest))]
[JsonSerializable(typeof(SetPriceResponse))]
public sealed partial class ContractsJson : JsonSerializerContext;
