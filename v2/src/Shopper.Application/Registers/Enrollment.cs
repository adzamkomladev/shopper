using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Shopper.Application.Access;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Registers;

public sealed record EnrollmentCode(string Code, DateTimeOffset ExpiresAt);

/// <summary>Turns a manager's six-digit code into a register with its own credential.</summary>
public sealed class Enrollment(CommandRunner commands)
{
    private const int Guesses = 5;
    private static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);

    public static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>One live code per shop, so a code always means one branch.</summary>
    public Task<EnrollmentCode> IssueAsync(CommandContext context, Guid branchId, CancellationToken ct) =>
        commands.RunAsync(
            "device.enrollment.issue",
            context,
            async scope =>
            {
                if (
                    context.ActorId is { } actor
                    && !await Grants.HoldsAsync(
                        scope.Db,
                        scope.OrgId,
                        actor,
                        Permissions.EnrollDevice,
                        branchId,
                        DateTimeOffset.UtcNow,
                        ct
                    )
                )
                    throw new RuleException("SCOPE", "You cannot set up a till at this branch.");
                var found = await scope.Db.FirstAsync(
                    $"SELECT true FROM branch WHERE org_id = {scope.OrgId} AND id = {branchId}",
                    r => r.GetBoolean(0),
                    ct
                );
                if (!found)
                    throw new RuleException("SCOPE", "That branch does not belong to this shop.");
                var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
                var issued = new EnrollmentCode(code, DateTimeOffset.UtcNow + CodeLife);
                await scope.Db.ExecuteAsync(
                    $"UPDATE device_enrollment SET consumed_at = now() WHERE org_id = {scope.OrgId} AND consumed_at IS NULL",
                    ct
                );
                var id = Guid.CreateVersion7();
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO device_enrollment (id, org_id, branch_id, code_hash, expires_at)
                    VALUES ({id}, {scope.OrgId}, {branchId}, {CanonicalJson.Sha256(code)}, {issued.ExpiresAt})
                    """,
                    ct
                );
                var payload = new JsonObject { ["branchId"] = branchId.ToString(), ["enrollmentId"] = id.ToString() };
                return new Outcome<EnrollmentCode>(issued, new AuditDetails(payload));
            },
            ct
        );

    /// <summary>A wrong code is an answer, not an exception, so the guess it used up is saved.</summary>
    public Task<(EnrollResponse? Register, ErrorResponse? Refused, int Status)> ConsumeAsync(
        EnrollRequest request,
        string appVersion,
        bool browser,
        CancellationToken ct
    ) =>
        commands.RunAsync<(EnrollResponse?, ErrorResponse?, int)>(
            "device.enrollment.consume",
            new CommandContext(request.OrgId, appVersion),
            async scope =>
            {
                var limit = commands.Licence?.ForShop(scope.OrgId).RequireActive().Terminals;
                var known = await scope.Db.FirstAsync($"SELECT true FROM org WHERE id = {scope.OrgId}", r => r.GetBoolean(0), ct);
                if (!known)
                    throw new RuleException("ENROLL_CODE", "That code is wrong or has expired. Ask for a new one.");
                var budget = await scope.Db.FirstAsync(
                    $"SELECT attempts, locked_until FROM enrollment_attempt WHERE org_id = {scope.OrgId} AND locked_until > now()",
                    r => (Attempts: r.GetInt32(0), Until: r.Time(1)),
                    ct
                );
                if (budget.Attempts >= Guesses)
                    return Refuse("Too many wrong codes. Try again later.", 429, budget.Until);
                var challenge = await scope.Db.FirstAsync(
                    $"""
                    UPDATE device_enrollment SET consumed_at = now()
                    WHERE org_id = {scope.OrgId} AND code_hash = {CanonicalJson.Sha256(request.Code)}
                      AND consumed_at IS NULL AND expires_at > now()
                    RETURNING branch_id
                    """,
                    r => (Guid?)r.GetGuid(0),
                    ct
                );
                if (challenge is not { } branchId)
                {
                    var until = budget.Attempts > 0 ? budget.Until : DateTimeOffset.UtcNow + Lockout;
                    await scope.Db.ExecuteAsync(
                        $"""
                        INSERT INTO enrollment_attempt (org_id, attempts, locked_until) VALUES ({scope.OrgId}, 1, {until})
                        ON CONFLICT (org_id) DO UPDATE SET attempts = {budget.Attempts + 1}, locked_until = {until}
                        """,
                        ct
                    );
                    return Refuse("That code is wrong or has expired. Ask for a new one.", 401, null);
                }
                // The command lock serializes enrolments. Refusal rolls the code consumption back.
                if (
                    limit is { } seats
                    && await scope.Db.FirstAsync(
                        $"SELECT count(*) >= {seats} FROM device_credential WHERE org_id={scope.OrgId} AND revoked_at IS NULL",
                        r => r.GetBoolean(0),
                        ct
                    )
                )
                    throw new RuleException("CONFLICT", "Register limit reached. Revoke an unused register or add a seat.");
                var register = await RegisterAsync(scope, branchId, request.Name.Trim(), browser, ct);
                scope.Announce(register.StoreId, Topics.Registers, 0);
                return Enrolled(register);
            },
            ct
        );

    private static async Task<EnrollResponse> RegisterAsync(
        CommandScope scope,
        Guid branchId,
        string name,
        bool browser,
        CancellationToken ct
    )
    {
        var deviceId = Guid.CreateVersion7();
        var token = NewToken();
        // The register's code comes from a trigger that counts the branch's registers.
        var code = await scope.Db.FirstAsync(
            $"""
            INSERT INTO device (id, org_id, branch_id, name, surface)
            VALUES ({deviceId}, {scope.OrgId}, {branchId}, {name}, {(browser ? "browser" : "desktop")}) RETURNING code
            """,
            r => r.GetString(0),
            ct
        );
        await scope.Db.ExecuteAsync(
            $"INSERT INTO device_credential (org_id, device_id, token_hash) VALUES ({scope.OrgId}, {deviceId}, {CanonicalJson.Sha256(token)})",
            ct
        );
        return (
            await scope.Db.FirstAsync(
                $"SELECT store_id, name, code FROM branch WHERE org_id = {scope.OrgId} AND id = {branchId}",
                r => new EnrollResponse(
                    deviceId,
                    branchId,
                    r.GetGuid(0),
                    r.GetString(1),
                    token,
                    new ReceiptCodes(r.GetString(2), code!)
                ),
                ct
            )
        )!;
    }

    private static Outcome<(EnrollResponse?, ErrorResponse?, int)> Enrolled(EnrollResponse register) =>
        new(
            (register, null, 201),
            new AuditDetails(new JsonObject { ["success"] = true, ["deviceId"] = register.DeviceId.ToString() })
        );

    private static Outcome<(EnrollResponse?, ErrorResponse?, int)> Refuse(string message, int status, DateTimeOffset? until) =>
        new(
            (null, new ErrorResponse(message, "ENROLL_CODE", until), status),
            new AuditDetails(new JsonObject { ["success"] = false })
        );
}
