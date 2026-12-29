using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Registers;

/// <summary>Signs a person in on one register for one working day. The session lists what they may do while offline.</summary>
public sealed class CashierLogin(CommandRunner commands, NpgsqlDataSource source)
{
    private const string WrongBranch = "You are not set up to work at this branch.";
    private static readonly TimeSpan WorkingDay = TimeSpan.FromHours(8);

    public async Task<(LoginResponse? Session, SignInRefusal? Refused)> SignInAsync(
        RegisterScope register,
        LoginRequest request,
        string appVersion,
        CancellationToken ct
    )
    {
        var (userId, matches) = request switch
        {
            { UserId: { } id, Pin: { } pin } => (id, await Identities.MatchesAsync(source, register.OrgId, id, pin, ct)),
            { Email: { } email, Password: { } password } => await Identities.MatchesAsync(
                source,
                register.OrgId,
                email,
                password,
                ct
            ),
            _ => throw new RuleException("SIGN_IN", "Enter a PIN, or an email and password."),
        };
        return await commands.RunAsync<(LoginResponse?, SignInRefusal?)>(
            "cashier.login",
            register.Context(appVersion),
            async scope =>
            {
                var (who, refused) = request.Pin is null
                    ? await Identities.ByPasswordAsync(scope, userId, matches, ct)
                    : await Identities.ByPinAsync(scope, userId, matches, ct);
                if (who is null)
                    return Refuse(userId, refused!);
                if (!await WorksHereAsync(scope, register, userId, ct))
                    return Refuse(userId, new SignInRefusal(WrongBranch, 403));
                var (session, audit) = await OpenAsync(scope, register, who, ct);
                return new Outcome<(LoginResponse?, SignInRefusal?)>((session, null), audit);
            },
            ct
        );
    }

    /// <summary>Someone already signed in on the web starts selling on this browser's register.</summary>
    public Task<LoginResponse> ContinueAsync(RegisterScope register, Identity who, string appVersion, CancellationToken ct) =>
        commands.RunAsync(
            "cashier.login",
            register.Context(appVersion),
            async scope =>
                await WorksHereAsync(scope, register, who.UserId, ct)
                    ? await OpenAsync(scope, register, who, ct)
                    : throw new RuleException("SCOPE", WrongBranch),
            ct
        );

    /// <summary>Someone with no branches listed works at all of them.</summary>
    private static async Task<bool> WorksHereAsync(CommandScope scope, RegisterScope register, Guid userId, CancellationToken ct)
    {
        var branches = await Grants.BranchesAsync(scope.Db, scope.OrgId, userId, ct);
        return branches.Count == 0 || branches.Contains(register.BranchId);
    }

    /// <summary>Who may use a PIN here. A register shows names to tap, so nobody types an email at the counter.</summary>
    public static async Task<StaffResponse> StaffAsync(NpgsqlConnection db, RegisterScope register, CancellationToken ct)
    {
        var staff = await db.QueryAsync(
            $"""
            SELECT u.id, u.name, r.name, u.email FROM member m
            JOIN "user" u ON u.org_id = m.org_id AND u.id = m.user_id
            JOIN role r ON r.org_id = m.org_id AND r.id = m.role_id
            JOIN cashier_pin p ON p.org_id = m.org_id AND p.user_id = m.user_id
            WHERE m.org_id = {register.OrgId} AND m.deactivated_at IS NULL
              AND (NOT EXISTS (SELECT 1 FROM member_branch b WHERE b.org_id = m.org_id AND b.member_id = m.id)
                OR EXISTS (SELECT 1 FROM member_branch b WHERE b.org_id = m.org_id AND b.member_id = m.id
                  AND b.branch_id = {register.BranchId}))
            ORDER BY u.name, u.id
            """,
            r => new StaffMember(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3)),
            ct
        );
        return (
            await db.FirstAsync(
                $"""
                SELECT o.name, b.name, d.name FROM device d JOIN org o ON o.id = d.org_id
                JOIN branch b ON b.org_id = d.org_id AND b.id = d.branch_id
                WHERE d.org_id = {register.OrgId} AND d.id = {register.DeviceId}
                """,
                r => new StaffResponse(r.GetString(0), r.GetString(1), r.GetString(2), staff),
                ct
            )
        )!;
    }

    private static async Task<Outcome<LoginResponse>> OpenAsync(
        CommandScope scope,
        RegisterScope register,
        Identity who,
        CancellationToken ct
    )
    {
        scope.Context = scope.Context with { ActorId = who.UserId, Role = who.RoleName };
        var permissions = await Grants.OfRoleAsync(scope.Db, scope.OrgId, who.RoleId, tillOnly: true, ct);
        var issuedAt = IsoTime.Truncate(DateTimeOffset.UtcNow);
        var session = new LoginResponse(
            Guid.CreateVersion7(),
            Enrollment.NewToken(),
            issuedAt,
            issuedAt + WorkingDay,
            permissions,
            who.RoleName,
            who.UserId,
            who.Name
        );
        var claims = new SessionClaims(
            session.Id,
            scope.OrgId,
            register.DeviceId,
            register.BranchId,
            who.UserId,
            who.RoleId,
            who.RoleName,
            CanonicalJson.Sha256(session.Token),
            session.IssuedAt,
            session.ExpiresAt,
            permissions
        );
        session = session with { Grant = await SessionGrants.SignAsync(scope, claims, ct) };
        var codes = new JsonArray([.. permissions.Select(p => JsonValue.Create(p))]);
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO cashier_session (id, org_id, device_id, branch_id, user_id, role_id, token_hash, issued_at, expires_at,
              permissions, role_name)
            VALUES ({session.Id}, {scope.OrgId}, {register.DeviceId}, {register.BranchId}, {who.UserId}, {who.RoleId},
              {claims.TokenHash}, {session.IssuedAt}, {session.ExpiresAt}, {(JsonNode)codes}, {who.RoleName})
            """,
            ct
        );
        var payload = new JsonObject { ["userId"] = who.UserId.ToString(), ["success"] = true };
        return new Outcome<LoginResponse>(session, new AuditDetails(payload));
    }

    private static Outcome<(LoginResponse?, SignInRefusal?)> Refuse(Guid userId, SignInRefusal refusal) =>
        new(
            (null, refusal),
            new AuditDetails(new JsonObject { ["userId"] = userId == Guid.Empty ? null : userId.ToString(), ["success"] = false })
        );
}
