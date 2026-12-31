using System.Text.Json.Nodes;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Access;

/// <summary>The v1 offline proof is the original token and a new session id. The parent stays the authority.</summary>
public sealed class OfflineSessions(CommandRunner commands, SessionGrants grants)
{
    /// <summary>
    /// Records what a request says of its session before the request is judged: first the server sign-in a restore lost,
    /// then an offline session that follows from it.
    /// </summary>
    /// <returns>Whether the offline session stands. Always false for a server session, which its own check decides.</returns>
    public async Task<bool> BringAsync(RegisterScope register, RegisterUpload upload, string version, CancellationToken ct)
    {
        var cut = upload.Offline is null ? upload.Proof.Length : upload.Proof.LastIndexOf('.');
        if (upload.Grant is { } grant && cut > 0)
            await grants.RestoreAsync(register, upload.Proof[..cut], grant, version, ct);
        return upload.Offline is { } offline && await AdoptAsync(register, upload.Proof, offline, version, ct);
    }

    private Task<bool> AdoptAsync(
        RegisterScope register,
        string proof,
        OfflineSession offline,
        string version,
        CancellationToken ct
    )
    {
        var cut = proof.LastIndexOf('.');
        if (
            cut < 1
            || !Guid.TryParseExact(proof.AsSpan(cut + 1), "D", out var id)
            || id.Version != 7
            || offline.Permissions.Length > 64
            || offline.Permissions.Any(p => p is not { Length: > 0 and <= 64 } || !OfflineSession.Allowed(p))
            || offline.ExpiresAt <= offline.IssuedAt
            || offline.ExpiresAt - offline.IssuedAt > OfflineSession.Length
        )
            return Task.FromResult(false);
        var hash = CanonicalJson.Sha256(proof);
        var parentHash = CanonicalJson.Sha256(proof[..cut]);
        return commands.RunAsync(
            "cashier.session.offline",
            register.Context(version),
            async scope =>
            {
                var parent = await scope.Db.FirstAsync(
                    $"""
                    SELECT s.user_id,s.role_id,s.role_name,s.issued_at,s.expires_at,
                        ARRAY(SELECT jsonb_array_elements_text(s.permissions)),
                        least({offline.ExpiresAt},m.deactivated_at,
                          (SELECT max(b.created_at) FROM member_branch b WHERE b.org_id=m.org_id AND b.member_id=m.id
                            HAVING NOT bool_or(b.branch_id=s.branch_id)))
                    FROM cashier_session s JOIN member m ON m.org_id=s.org_id AND m.user_id=s.user_id
                    WHERE s.org_id={scope.OrgId} AND s.id={offline.ParentSessionId} AND s.device_id={register.DeviceId}
                      AND s.branch_id={register.BranchId} AND s.token_hash={parentHash}
                      AND s.revoked_at IS NULL AND s.parent_session_id IS NULL
                    """,
                    r => new
                    {
                        User = r.GetGuid(0),
                        Role = r.GetGuid(1),
                        Name = r.GetString(2),
                        Start = r.Time(3),
                        End = r.Time(4),
                        Permissions = r.GetFieldValue<string[]>(5),
                        Until = r.Time(6),
                    },
                    ct
                );
                if (
                    parent is null
                    || offline.IssuedAt < parent.Start
                    || offline.IssuedAt > parent.End + OfflineSession.Window
                    || offline.IssuedAt >= parent.Until
                    || offline.IssuedAt > DateTimeOffset.UtcNow.AddMinutes(1)
                )
                    return new Outcome<bool>(false, null);
                var prior = await scope.Db.FirstAsync(
                    $"""
                    SELECT token_hash={hash} AND parent_session_id={offline.ParentSessionId} AND device_id={register.DeviceId}
                        AND branch_id={register.BranchId} AND revoked_at IS NULL
                    FROM cashier_session WHERE org_id={scope.OrgId} AND id={id} AND token_hash NOT LIKE 'moved:%'
                    """,
                    r => (bool?)r.GetBoolean(0),
                    ct
                );
                if (prior.HasValue)
                    return new Outcome<bool>(prior.Value, null);
                foreach (var permission in offline.Permissions.Distinct())
                    if (
                        !parent.Permissions.Contains(permission)
                        || !await Grants.HoldsAsync(
                            scope.Db,
                            scope.OrgId,
                            parent.User,
                            permission,
                            register.BranchId,
                            offline.IssuedAt,
                            ct
                        )
                    )
                        return new Outcome<bool>(false, null);
                var permissions = new JsonArray([.. offline.Permissions.Select(p => JsonValue.Create(p))]);
                var added = await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO cashier_session (id,org_id,device_id,branch_id,user_id,role_id,role_name,token_hash,
                        issued_at,expires_at,permissions,parent_session_id)
                    VALUES ({id},{scope.OrgId},{register.DeviceId},{register.BranchId},{parent.User},{parent.Role},{parent.Name},
                        {hash},{offline.IssuedAt},{parent.Until},{(JsonNode)permissions},{offline.ParentSessionId})
                    ON CONFLICT (id) DO UPDATE SET token_hash=excluded.token_hash,
                        expires_at=least(cashier_session.expires_at,excluded.expires_at)
                    WHERE cashier_session.org_id=excluded.org_id AND cashier_session.device_id=excluded.device_id
                        AND cashier_session.branch_id=excluded.branch_id AND cashier_session.user_id=excluded.user_id
                        AND cashier_session.role_id=excluded.role_id AND cashier_session.issued_at=excluded.issued_at
                        AND cashier_session.parent_session_id=excluded.parent_session_id AND cashier_session.revoked_at IS NULL
                        AND excluded.permissions @> cashier_session.permissions AND cashier_session.token_hash LIKE 'moved:%'
                    """,
                    ct
                );
                if (added == 0)
                    return new Outcome<bool>(false, null);
                scope.Context = scope.Context with { ActorId = parent.User, Role = parent.Name };
                var audit = new JsonObject
                {
                    ["parentSessionId"] = offline.ParentSessionId.ToString(),
                    ["permissions"] = permissions,
                    ["issuedAt"] = IsoTime.Format(offline.IssuedAt),
                    ["expiresAt"] = IsoTime.Format(parent.Until),
                };
                return new Outcome<bool>(true, new AuditDetails(audit) { Entity = "session", EntityId = id });
            },
            ct
        );
    }
}
