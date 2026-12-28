using System.Net.Http.Json;
using System.Text.Json.Serialization.Metadata;
using Shopper.Contracts;
using Shopper.Domain.Customers;
using Shopper.Domain.Refunds;

namespace Shopper.Sync;

/// <summary>Customers and their accounts, mobile money, and refunds.</summary>
public sealed partial class ShopClient
{
    public Task<CustomerReply> SendCustomerAsync(CustomerUpload upload, CancellationToken ct = default) =>
        PostAsync("/api/sync/customers", upload, ContractsJson.Default.CustomerUpload, ContractsJson.Default.CustomerReply, ct);

    public Task<AccountPaymentReply> SendAccountPaymentAsync(AccountPaymentUpload upload, CancellationToken ct = default) =>
        PostAsync(
            "/api/sync/accounts/payments",
            upload,
            ContractsJson.Default.AccountPaymentUpload,
            ContractsJson.Default.AccountPaymentReply,
            ct
        );

    public Task<RefundReply> SendRefundAsync(RefundUpload upload, CancellationToken ct = default) =>
        PostAsync("/api/sync/refunds", upload, ContractsJson.Default.RefundUpload, ContractsJson.Default.RefundReply, ct);

    public Task<AccountView> AccountAsync(Guid customerId, AccountRequest request, CancellationToken ct = default) =>
        PostAsync(
            $"/api/sync/customers/{customerId}/account",
            request,
            ContractsJson.Default.AccountRequest,
            ContractsJson.Default.AccountView,
            ct
        );

    public Task<HoldReply> HoldAsync(HoldRequest request, CancellationToken ct = default) =>
        PostAsync("/api/sync/customers/holds", request, ContractsJson.Default.HoldRequest, ContractsJson.Default.HoldReply, ct);

    public Task<HoldReply> ReleaseAsync(Guid holdId, ReleaseRequest request, CancellationToken ct = default) =>
        PostAsync(
            $"/api/sync/customers/holds/{holdId}/release",
            request,
            ContractsJson.Default.ReleaseRequest,
            ContractsJson.Default.HoldReply,
            ct
        );

    /// <summary>A sale made on any of the store's registers, with what its refunds already gave back.</summary>
    public Task<SoldSale> SaleAsync(string receiptNumber, CancellationToken ct = default) =>
        GetAsync($"/api/sync/sales/lookup?receipt={Uri.EscapeDataString(receiptNumber)}", ContractsJson.Default.SoldSale, ct);

    public Task<MomoView> StartMomoAsync(MomoRequest request, string proof, CancellationToken ct = default) =>
        SignedAsync(
            HttpMethod.Post,
            "/api/payments/momo",
            proof,
            JsonContent.Create(request, ContractsJson.Default.MomoRequest),
            ContractsJson.Default.MomoView,
            ct
        );

    public Task<MomoView> MomoAsync(string reference, string proof, CancellationToken ct = default) =>
        SignedAsync(HttpMethod.Get, $"/api/payments/momo/{reference}", proof, null, ContractsJson.Default.MomoView, ct);

    public Task<MomoView> SendMomoCodeAsync(string reference, string code, string proof, CancellationToken ct = default) =>
        SignedAsync(
            HttpMethod.Post,
            $"/api/payments/momo/{reference}/otp",
            proof,
            JsonContent.Create(new MomoCode(code), ContractsJson.Default.MomoCode),
            ContractsJson.Default.MomoView,
            ct
        );

    /// <summary>For a request made by the person signed in, not by the till itself.</summary>
    private Task<TOut> SignedAsync<TOut>(
        HttpMethod method,
        string path,
        string proof,
        HttpContent? body,
        JsonTypeInfo<TOut> shape,
        CancellationToken ct
    ) =>
        SendAsync(
            new HttpRequestMessage(method, path) { Content = body, Headers = { { Protocol.SessionHeader, proof } } },
            shape,
            ct
        );
}
