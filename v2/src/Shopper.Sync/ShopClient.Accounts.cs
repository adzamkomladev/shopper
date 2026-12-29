using System.Net.Http.Json;
using System.Text.Json.Serialization.Metadata;
using Shopper.Contracts;
using Shopper.Domain.Customers;
using Shopper.Domain.Refunds;

namespace Shopper.Sync;

/// <summary>Customers and their accounts, mobile money, and refunds.</summary>
public sealed partial class ShopClient
{
    public async Task<StockReply> SendStockAsync(StockUpload upload, CancellationToken ct = default)
    {
        var (sends, answers) = (ContractsJson.Default.StockUpload, ContractsJson.Default.StockReply);
        var reply = await PostAsync("/api/sync/stock", upload, sends, answers, ct);
        return Decided(reply, upload.RequestId, reply.RequestId, reply.Accepted, reply.Rejected);
    }

    public async Task<CustomerReply> SendCustomerAsync(CustomerUpload upload, CancellationToken ct = default)
    {
        var (sends, answers) = (ContractsJson.Default.CustomerUpload, ContractsJson.Default.CustomerReply);
        var reply = await PostAsync("/api/sync/customers", upload, sends, answers, ct);
        return Decided(reply, upload.RequestId, reply.RequestId, reply.Accepted, reply.Rejected);
    }

    public async Task<AccountPaymentReply> SendAccountPaymentAsync(AccountPaymentUpload upload, CancellationToken ct = default)
    {
        var (sends, answers) = (ContractsJson.Default.AccountPaymentUpload, ContractsJson.Default.AccountPaymentReply);
        var reply = await PostAsync("/api/sync/accounts/payments", upload, sends, answers, ct);
        return Decided(reply, upload.RequestId, reply.RequestId, reply.Accepted, reply.Rejected);
    }

    public async Task<RefundReply> SendRefundAsync(RefundUpload upload, CancellationToken ct = default)
    {
        var (sends, answers) = (ContractsJson.Default.RefundUpload, ContractsJson.Default.RefundReply);
        var reply = await PostAsync("/api/sync/refunds", upload, sends, answers, ct);
        return Decided(reply, upload.RequestId, reply.RequestId, reply.Accepted, reply.Rejected);
    }

    /// <summary>An answer that neither takes a document nor refuses it is no answer: money may hang on it.</summary>
    private static T Decided<T>(T reply, Guid asked, Guid answered, object? accepted, Rejection? rejected) =>
        asked == answered && (accepted is null) != (rejected is null)
            ? reply
            : throw new ServerUnreachable("The shop's server gave no clear answer.");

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

    /// <summary>Every payment this cashier asked for on this till that is on no sale.</summary>
    public async Task<IReadOnlyList<MomoView>> UnusedMomoAsync(string proof, CancellationToken ct = default) =>
        (await SignedAsync(HttpMethod.Get, "/api/payments/momo", proof, null, ContractsJson.Default.MomoList, ct)).Payments;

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
