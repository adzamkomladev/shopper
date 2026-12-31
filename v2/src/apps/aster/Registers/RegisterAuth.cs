using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Registers;
using Shopper.Apps.Aster.Setup;
using Shopper.Contracts;
using Shopper.Domain;

namespace Shopper.Apps.Aster.Registers;

/// <summary>Finds the register behind a request from its credential.</summary>
internal static class RegisterAuth
{
    private const string Scheme = "Bearer ";

    public static async Task<RegisterScope?> ResolveAsync(HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        var authorization = http.Request.Headers.Authorization.ToString();
        if (
            !authorization.StartsWith(Scheme, StringComparison.Ordinal)
            || !Guid.TryParse(http.Request.Headers[Protocol.DeviceHeader], out var deviceId)
        )
            return null;
        await using var db = await source.OpenConnectionAsync(ct);
        return await RegisterScope.ResolveAsync(db, deviceId, authorization[Scheme.Length..], ct);
    }

    public static async Task<RegisterScope> RequireAsync(HttpContext http, NpgsqlDataSource source, CancellationToken ct) =>
        await ResolveAsync(http, source, ct) ?? throw new RuleException("INVALID_DEVICE", "This register is not enrolled here.");

    /// <summary>Any document can be the first to arrive after an offline sign-in or a restore. Its normal check decides acceptance.</summary>
    public static async Task<RegisterScope> RequireAsync(
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct,
        RegisterUpload upload
    )
    {
        var register = await RequireAsync(http, source, ct);
        await http.RequestServices.GetRequiredService<OfflineSessions>().BringAsync(register, upload, Build.Version, ct);
        return register;
    }

    /// <summary>The signed-in cashier's session token, for what only a person may do.</summary>
    public static string ProofOf(HttpContext http) => http.Request.Headers[Protocol.SessionHeader].ToString();
}
