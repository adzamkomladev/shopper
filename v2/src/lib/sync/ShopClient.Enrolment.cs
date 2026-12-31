using Shopper.Contracts;

namespace Shopper.Sync;

public sealed partial class ShopClient
{
    public Task<ShopResponse> ShopAsync(CancellationToken ct = default, string? slug = null) =>
        GetAsync(
            slug is null ? "/api/shop" : $"/api/shop?slug={Uri.EscapeDataString(slug)}",
            ContractsJson.Default.ShopResponse,
            ct
        );

    public Task<EnrollResponse> EnrollAsync(EnrollRequest request, CancellationToken ct = default) =>
        PostAsync("/api/devices/enroll", request, ContractsJson.Default.EnrollRequest, ContractsJson.Default.EnrollResponse, ct);
}
