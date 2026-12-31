using System.Net.Http.Json;
using Shopper.Contracts;

namespace Shopper.Sync;

public sealed partial class ShopClient
{
    public Task<DeskLogin> ManageAsync(string email, string password, string shopCode, CancellationToken ct = default) =>
        PostAsync(
            "/api/manage/login",
            new DeskCredentials(email, password, shopCode),
            ContractsJson.Default.DeskCredentials,
            ContractsJson.Default.DeskLogin,
            ct
        );

    public Task<DeskView> DeskAsync(
        string section,
        string search,
        string day,
        int page,
        string proof,
        CancellationToken ct = default,
        int? days = null
    ) =>
        SignedAsync(
            HttpMethod.Get,
            $"/api/manage?section={Uri.EscapeDataString(section)}&search={Uri.EscapeDataString(search)}&day={Uri.EscapeDataString(day)}&page={page}"
                + (days is null ? "" : $"&days={days}"),
            proof,
            null,
            ContractsJson.Default.DeskView,
            ct
        );

    public Task<DeskResult> SubmitAsync(DeskEdit edit, string proof, CancellationToken ct = default) =>
        SignedAsync(
            HttpMethod.Post,
            "/api/manage",
            proof,
            JsonContent.Create(edit, ContractsJson.Default.DeskEdit),
            ContractsJson.Default.DeskResult,
            ct
        );
}
