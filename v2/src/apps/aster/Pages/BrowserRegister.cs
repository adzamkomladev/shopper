using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Checkout;
using Shopper.Application.Registers;
using Shopper.Apps.Aster.Setup;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Pages;

/// <summary>
/// A browser that sells is a register like any till: enrolled at a branch, with its own credential and receipt numbers.
/// Both secrets sit in sealed cookies that page scripts cannot read.
/// </summary>
internal sealed class BrowserRegister(
    Enrollment enrollment,
    CashierLogin cashiers,
    CommandRunner commands,
    NpgsqlDataSource source,
    IDataProtectionProvider protection
)
{
    private const string DeviceCookie = "shopper.register";
    private const string SessionCookie = "shopper.session";
    private readonly IDataProtector _seal = protection.CreateProtector("browser-register");

    internal sealed record Device(Guid Id, string Token);

    internal sealed record Session(Guid Id, Guid DeviceId, Guid UserId, string Token, DateTimeOffset ExpiresAt);

    public async Task<RegisterScope?> ScopeAsync(HttpContext http, WebUser user, CancellationToken ct)
    {
        if (Open(http, DeviceCookie, RegisterCookies.Default.Device) is not { } device)
            return null;
        await using var db = await source.OpenConnectionAsync(ct);
        var scope = await RegisterScope.ResolveAsync(db, device.Id, device.Token, ct);
        return scope?.OrgId == user.OrgId && (user.Branches.Length == 0 || user.Branches.Contains(scope.BranchId)) ? scope : null;
    }

    public async Task EnrollAsync(HttpContext http, WebUser user, Guid branchId, string name, CancellationToken ct)
    {
        user.Require(Permissions.EnrollDevice);
        var context = new CommandContext(user.OrgId, Build.Version) { ActorId = user.Who.UserId, Role = user.Who.RoleName };
        var code = await enrollment.IssueAsync(context, branchId, ct);
        var request = new EnrollRequest(user.OrgId, code.Code, name);
        var (made, refused, _) = await enrollment.ConsumeAsync(request, Build.Version, browser: true, ct);
        if (made is null)
            throw new RuleException(refused!.Code ?? "ENROLL_CODE", refused.Error);
        Seal(
            http,
            DeviceCookie,
            new Device(made.DeviceId, made.DeviceToken),
            RegisterCookies.Default.Device,
            TimeSpan.FromDays(400)
        );
    }

    /// <summary>The signed-in person selling here. Their selling session opens by itself, and again after eight hours.</summary>
    public async Task<Cashier> CashierAsync(HttpContext http, WebUser user, CancellationToken ct)
    {
        user.Require(Permissions.Sell);
        var register = await ScopeAsync(http, user, ct)
            ?? throw new RuleException("NO_REGISTER", "Set this browser up as a register first.");
        var open = Open(http, SessionCookie, RegisterCookies.Default.Session);
        if (open is { } held && held.DeviceId == register.DeviceId && held.UserId == user.Who.UserId && await LiveAsync(held, ct))
            return new Cashier(register, held.UserId, held.Id, held.Token);
        var opened = await cashiers.ContinueAsync(register, user.Who, Build.Version, ct);
        var session = new Session(opened.Id, register.DeviceId, opened.UserId, opened.Token, opened.ExpiresAt);
        Seal(http, SessionCookie, session, RegisterCookies.Default.Session, TimeSpan.FromHours(8));
        return new Cashier(register, session.UserId, session.Id, session.Token);
    }

    /// <summary>Signing out closes the selling session; the browser stays a register for the next person.</summary>
    public async Task LeaveAsync(HttpContext http, WebUser user, CancellationToken ct)
    {
        if (Open(http, SessionCookie, RegisterCookies.Default.Session) is not { } session)
            return;
        http.Response.Cookies.Delete(SessionCookie);
        var context = new CommandContext(user.OrgId, Build.Version) { ActorId = user.Who.UserId, DeviceId = session.DeviceId };
        await commands.RunAsync(
            "cashier.logout",
            context,
            async scope =>
            {
                await scope.Db.ExecuteAsync(
                    $"UPDATE cashier_session SET revoked_at = now() WHERE org_id = {scope.OrgId} AND id = {session.Id} AND user_id = {user.Who.UserId}",
                    ct
                );
                return new Outcome<int>(0, new AuditDetails(new JsonObject { ["sessionId"] = session.Id.ToString() }));
            },
            ct
        );
    }

    private async Task<bool> LiveAsync(Session session, CancellationToken ct)
    {
        if (session.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(5))
            return false;
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.FirstAsync(
            $"SELECT true FROM cashier_session WHERE id = {session.Id} AND revoked_at IS NULL",
            r => r.GetBoolean(0),
            ct
        );
    }

    private T? Open<T>(HttpContext http, string name, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
        where T : class
    {
        if (http.Request.Cookies[name] is not { } sealedText)
            return null;
        try
        {
            return JsonSerializer.Deserialize(_seal.Unprotect(sealedText), type);
        }
        // Sealed by a server that is gone, or tampered with. Either way this browser is not a register here.
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    private void Seal<T>(
        HttpContext http,
        string name,
        T value,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type,
        TimeSpan life
    ) =>
        http.Response.Cookies.Append(
            name,
            _seal.Protect(JsonSerializer.Serialize(value, type)),
            new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = http.Request.IsHttps,
                MaxAge = life,
                IsEssential = true,
            }
        );
}

[JsonSerializable(typeof(BrowserRegister.Device))]
[JsonSerializable(typeof(BrowserRegister.Session))]
internal sealed partial class RegisterCookies : JsonSerializerContext;
