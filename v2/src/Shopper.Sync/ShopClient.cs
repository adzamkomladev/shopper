using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Shopper.Contracts;

namespace Shopper.Sync;

/// <summary>The register's identity towards its server.</summary>
public sealed record DeviceCredential(Guid DeviceId, string Token);

/// <summary>Every request a till makes. A refusal throws <see cref="ServerRefused"/>, silence <see cref="ServerUnreachable"/>.</summary>
public sealed partial class ShopClient : IDisposable
{
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);
    private readonly HttpClient _http;
    private readonly DeviceCredential? _device;

    public ShopClient(Uri server, ServerTrust trust, DeviceCredential? device = null)
    {
        _device = device;
        _http = new HttpClient(trust.Handler()) { BaseAddress = server, Timeout = Timeout.InfiniteTimeSpan };
        if (device is null)
            return;
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", device.Token);
        _http.DefaultRequestHeaders.Add(Protocol.DeviceHeader, device.DeviceId.ToString());
        _http.DefaultRequestHeaders.Add(Protocol.Header, Protocol.Version.ToString());
    }

    public Task<ShopResponse> ShopAsync(CancellationToken ct = default) =>
        GetAsync("/api/shop", ContractsJson.Default.ShopResponse, ct);

    public Task<EnrollResponse> EnrollAsync(EnrollRequest request, CancellationToken ct = default) =>
        PostAsync("/api/devices/enroll", request, ContractsJson.Default.EnrollRequest, ContractsJson.Default.EnrollResponse, ct);

    public Task<StaffResponse> StaffAsync(CancellationToken ct = default) =>
        GetAsync("/api/devices/staff", ContractsJson.Default.StaffResponse, ct);

    public Task<LoginResponse> SignInAsync(Guid userId, string pin, CancellationToken ct = default) =>
        PostAsync(
            "/api/cashiers/login",
            new LoginRequest(_device!.DeviceId, _device.Token, userId, pin),
            ContractsJson.Default.LoginRequest,
            ContractsJson.Default.LoginResponse,
            ct
        );

    public Task<EnrollResponse> RelocateAsync(RelocateRequest request, CancellationToken ct) =>
        PostAsync(
            "/api/devices/relocate",
            request,
            ContractsJson.Default.RelocateRequest,
            ContractsJson.Default.EnrollResponse,
            ct
        );

    public async Task<HandshakeResponse> HandshakeAsync(
        HandshakeRequest request,
        CancellationToken ct = default,
        Func<JsonElement, CancellationToken, Task>? relocate = null
    )
    {
        var reply = await PostAsync(
            "/api/sync/handshake",
            request,
            ContractsJson.Default.HandshakeRequest,
            ContractsJson.Default.JsonElement,
            ct
        );
        // A v1 move handshake deliberately omits the allocation and all held counts. Never treat them as zero.
        if (reply.ValueKind == JsonValueKind.Object && !reply.TryGetProperty("receipts", out _))
        {
            if (relocate != null && reply.TryGetProperty("relocation", out var message))
                await relocate(message, ct);
            throw new ServerRefused(423, "MOVING", "The shop is moving. Keep this till and its queued work until handover.");
        }
        try
        {
            return reply.Deserialize(ContractsJson.Default.HandshakeResponse) ?? throw new JsonException();
        }
        catch (JsonException error)
        {
            throw new ServerUnreachable("The shop returned an invalid handshake.", error, true);
        }
    }

    public Task<PushResponse> PushAsync(PushRequest request, CancellationToken ct = default) =>
        PostAsync("/api/sync/push", request, ContractsJson.Default.PushRequest, ContractsJson.Default.PushResponse, ct);

    public Task<PullResponse> ChangesAsync(string cursor, bool bootstrapped, CancellationToken ct = default) =>
        GetAsync(
            $"/api/sync/changes?cursor={cursor}&bootstrapped={(bootstrapped ? "true" : "false")}",
            ContractsJson.Default.PullResponse,
            ct
        );

    public Task<SnapshotResponse> SnapshotAsync(CancellationToken ct = default) =>
        GetAsync("/api/sync/snapshot", ContractsJson.Default.SnapshotResponse, ct);

    public Task<ApproverList> ApproversAsync(CancellationToken ct = default) =>
        GetAsync("/api/sync/approvers", ContractsJson.Default.ApproverList, ct);

    public Task<SignaturesReply> SignaturesAsync(SignaturesRequest asked, CancellationToken ct = default) =>
        PostAsync(
            "/api/sync/snapshot/signatures",
            asked,
            ContractsJson.Default.SignaturesRequest,
            ContractsJson.Default.SignaturesReply,
            ct
        );

    /// <summary>A price belongs to the whole shop, so changing one needs the server and the person signed in.</summary>
    public Task<SetPriceResponse> SetPriceAsync(
        Guid productId,
        SetPriceRequest price,
        string proof,
        CancellationToken ct = default
    ) =>
        SignedAsync(
            HttpMethod.Post,
            $"/api/prices/{productId}",
            proof,
            JsonContent.Create(price, ContractsJson.Default.SetPriceRequest),
            ContractsJson.Default.SetPriceResponse,
            ct
        );

    public void Dispose() => _http.Dispose();

    private Task<TOut> GetAsync<TOut>(string path, JsonTypeInfo<TOut> shape, CancellationToken ct) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Get, path), shape, ct);

    private Task<TOut> PostAsync<TIn, TOut>(
        string path,
        TIn body,
        JsonTypeInfo<TIn> bodyShape,
        JsonTypeInfo<TOut> shape,
        CancellationToken ct
    ) => SendAsync(new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, bodyShape) }, shape, ct);

    private Task<TOut> SendAsync<TOut>(HttpRequestMessage request, JsonTypeInfo<TOut> shape, CancellationToken ct) =>
        SendAsync(
            request,
            async (content, token) => await content.ReadFromJsonAsync(shape, token) ?? throw new JsonException("Empty answer"),
            ct
        );

    private async Task<TOut> SendAsync<TOut>(
        HttpRequestMessage request,
        Func<HttpContent, CancellationToken, Task<TOut>> read,
        CancellationToken ct,
        TimeSpan? timeout = null
    )
    {
        using var sent = request;
        // Its own clock, so that a server too slow to answer is told from one that was never reached.
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(timeout ?? RequestTimeout);
        try
        {
            using var response = await _http.SendAsync(sent, patience.Token);
            if (response.IsSuccessStatusCode)
                return await read(response.Content, patience.Token);
            // A gateway's or a crash's answer says nothing about this request; a limiter's says to wait.
            var refusal = await RefusalAsync(response, patience.Token);
            // Storage that is switched off is the server's own answer, not a fault.
            if (refusal is null || ((int)response.StatusCode >= 500 && refusal.Code != "STORAGE_OFF"))
                throw new ServerUnreachable($"The server answered {(int)response.StatusCode}.");
            throw new ServerRefused((int)response.StatusCode, refusal.Code, refusal.Error, refusal.LockedUntil);
        }
        catch (Exception failed) when (failed is HttpRequestException or JsonException or IOException)
        {
            var reached =
                (failed as HttpRequestException)?.HttpRequestError
                is not (
                    HttpRequestError.ConnectionError
                    or HttpRequestError.NameResolutionError
                    or HttpRequestError.SecureConnectionError
                );
            throw new ServerUnreachable("The shop's server cannot be reached.", failed, reached);
        }
        catch (OperationCanceledException late) when (!ct.IsCancellationRequested)
        {
            throw new ServerUnreachable("The shop's server took too long to answer.", late, patience.IsCancellationRequested);
        }
    }

    private static async Task<ErrorResponse?> RefusalAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync(ContractsJson.Default.ErrorResponse, ct);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
