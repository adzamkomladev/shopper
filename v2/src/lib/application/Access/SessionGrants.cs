using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Npgsql;
using Shopper.Application.Registers;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Access;

/// <summary>What a sign-in was, as the box signed it. Names and format are v1's, whose tills hold grants too.</summary>
public sealed record SessionClaims(
    Guid Id,
    Guid OrgId,
    Guid DeviceId,
    Guid BranchId,
    Guid UserId,
    Guid RoleId,
    string RoleName,
    string TokenHash,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<string> Permissions
);

/// <summary>
/// The till keeps the signed copy of its sign-in, so a box restored from an older backup can record that sign-in again.
/// Accepted limit, as in v1: a revocation made after the backup was lost with it.
/// </summary>
public sealed class SessionGrants(CommandRunner commands, NpgsqlDataSource source)
{
    private const int Longest = 4096;

    /// <summary>Signs with the shop's key, which its first sign-in creates.</summary>
    public static async Task<string> SignAsync(CommandScope scope, SessionClaims claims, CancellationToken ct)
    {
        var fresh = RandomNumberGenerator.GetHexString(64, lowercase: true);
        await scope.Db.ExecuteAsync(
            $"INSERT INTO session_key (org_id, key) VALUES ({scope.OrgId}, {fresh}) ON CONFLICT (org_id) DO NOTHING",
            ct
        );
        var key = await scope.Db.FirstAsync($"SELECT key FROM session_key WHERE org_id = {scope.OrgId}", r => r.GetString(0), ct);
        var body = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claims, GrantJson.Default.SessionClaims));
        return $"{body}.{Mac(key!, body)}";
    }

    /// <summary>
    /// Records a lost sign-in once. A grant that does not check out records nothing, and the request's own session check
    /// then refuses it. A v1 move omits the token hash but retains the original session and its restrictions.
    /// </summary>
    public async Task RestoreAsync(RegisterScope register, string proof, string grant, string version, CancellationToken ct)
    {
        var hash = CanonicalJson.Sha256(proof);
        string? key;
        await using (var db = await source.OpenConnectionAsync(ct))
            key = await db.FirstAsync(
                $"""
                SELECT key FROM session_key WHERE org_id = {register.OrgId} AND NOT EXISTS
                  (SELECT 1 FROM cashier_session s WHERE s.org_id = {register.OrgId} AND s.token_hash = {hash})
                """,
                r => r.GetString(0),
                ct
            );
        if (
            key is null
            || Read(key, grant) is not { } claims
            || claims.OrgId != register.OrgId
            || claims.DeviceId != register.DeviceId
            || claims.BranchId != register.BranchId
            || claims.TokenHash != hash
        )
            return;
        await commands.RunAsync(
            "cashier.session.restore",
            register.Context(version),
            scope => RecordAsync(scope, claims, ct),
            ct
        );
    }

    private static async Task<Outcome<bool>> RecordAsync(CommandScope scope, SessionClaims claims, CancellationToken ct)
    {
        // Ends where the member was deactivated or moved to other branches, if that came first.
        var until = await scope.Db.FirstAsync(
            $"""
            SELECT least({claims.ExpiresAt}, m.deactivated_at,
              (SELECT max(b.created_at) FROM member_branch b WHERE b.org_id = m.org_id AND b.member_id = m.id
                HAVING NOT bool_or(b.branch_id = {claims.BranchId})))
            FROM member m WHERE m.org_id = {scope.OrgId} AND m.user_id = {claims.UserId} AND m.role_id = {claims.RoleId}
            """,
            r => (DateTimeOffset?)r.Time(0),
            ct
        );
        if (until is not { } expiresAt)
            return new Outcome<bool>(false, null);
        var permissions = new JsonArray();
        foreach (var code in claims.Permissions)
            if (await Grants.HoldsAsync(scope.Db, scope.OrgId, claims.UserId, code, claims.BranchId, claims.IssuedAt, ct))
                permissions.Add((JsonNode)code);
        if (permissions.Count == 0)
            return new Outcome<bool>(false, null);
        var added = await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO cashier_session (id, org_id, device_id, branch_id, user_id, role_id, role_name, token_hash,
              issued_at, expires_at, permissions)
            VALUES ({claims.Id}, {scope.OrgId}, {claims.DeviceId}, {claims.BranchId}, {claims.UserId}, {claims.RoleId},
              {claims.RoleName}, {claims.TokenHash}, {claims.IssuedAt}, {expiresAt}, {(JsonNode)permissions})
            ON CONFLICT (id) DO UPDATE SET token_hash=excluded.token_hash,
              expires_at=least(cashier_session.expires_at,excluded.expires_at),
              permissions=(SELECT coalesce(jsonb_agg(code),'[]'::jsonb)
                FROM jsonb_array_elements_text(cashier_session.permissions) code WHERE excluded.permissions ? code)
            WHERE cashier_session.org_id=excluded.org_id AND cashier_session.device_id=excluded.device_id
              AND cashier_session.branch_id=excluded.branch_id AND cashier_session.user_id=excluded.user_id
              AND cashier_session.role_id=excluded.role_id AND cashier_session.issued_at=excluded.issued_at
              AND cashier_session.revoked_at IS NULL AND cashier_session.parent_session_id IS NULL
              AND cashier_session.token_hash LIKE 'moved:%'
            """,
            ct
        );
        if (added == 0)
            return new Outcome<bool>(false, null);
        scope.Context = scope.Context with { ActorId = claims.UserId, Role = claims.RoleName };
        var audit = new JsonObject
        {
            ["userId"] = claims.UserId.ToString(),
            ["permissions"] = permissions,
            ["issuedAt"] = IsoTime.Format(claims.IssuedAt),
            ["expiresAt"] = IsoTime.Format(expiresAt),
        };
        return new Outcome<bool>(true, new AuditDetails(audit) { Entity = "session", EntityId = claims.Id });
    }

    /// <summary>Nothing in the grant is read before its signature holds.</summary>
    private static SessionClaims? Read(string key, string grant)
    {
        var cut = grant.LastIndexOf('.');
        if (
            cut < 1
            || grant.Length > Longest
            || !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(Mac(key, grant[..cut])),
                Encoding.UTF8.GetBytes(grant[(cut + 1)..])
            )
        )
            return null;
        try
        {
            return JsonSerializer.Deserialize(Base64Url.DecodeFromChars(grant.AsSpan(0, cut)), GrantJson.Default.SessionClaims);
        }
        catch (Exception unreadable) when (unreadable is JsonException or FormatException)
        {
            return null;
        }
    }

    private static string Mac(string key, string body) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(body)));
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    Converters = [typeof(IsoTime)],
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(SessionClaims))]
internal sealed partial class GrantJson : JsonSerializerContext;
