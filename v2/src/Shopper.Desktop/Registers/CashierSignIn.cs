using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Sync;

namespace Shopper.Desktop.Registers;

/// <summary>
/// Signs a cashier in with their PIN. The server decides when it can be reached; otherwise someone who signed in here
/// before can resume, with fewer permissions once their original session ends.
/// </summary>
public sealed class CashierSignIn(
    RegisterFile register,
    ShopClient client,
    LocalStore store,
    LocalCommands commands,
    TillClock clock
)
{
    private const int MostFailures = 5;
    private static readonly TimeSpan Lock = TimeSpan.FromMinutes(15);

    /// <summary>The people to choose from: the server's list, or those who have signed in here.</summary>
    public async Task<IReadOnlyList<StaffMember>> StaffAsync(CancellationToken ct = default)
    {
        try
        {
            return (await client.StaffAsync(ct)).Staff;
        }
        catch (Exception away) when (away is ServerUnreachable or ServerRefused)
        {
            return await store.ReadAsync(db =>
                db.Query(
                    $"""
                    SELECT t.user_id, t.name, coalesce(s.role_name, ''), t.email FROM till_staff t
                    LEFT JOIN host_session s ON s.id = t.last_session_id WHERE t.org_id = {register.OrgId} ORDER BY t.name
                    """,
                    r => new StaffMember(r.Id(0), r.GetString(1), r.GetString(2), r.GetString(3))
                )
            );
        }
    }

    public async Task<Cashier> SignInAsync(StaffMember who, string pin, CancellationToken ct = default)
    {
        try
        {
            var session = await client.SignInAsync(who.UserId, pin, ct);
            // Hashing is slow on purpose, so it stays off the store's thread.
            var verifier = await Task.Run(() => PasswordHash.Create(pin), ct);
            await KeepAsync(who, session, verifier);
            return new Cashier(session);
        }
        catch (ServerUnreachable)
        {
            return await OfflineAsync(who, pin, ct);
        }
        catch (ServerRefused refused)
        {
            throw new RuleException(refused.Code ?? "SIGN_IN", refused.Message);
        }
    }

    public Task SignOutAsync(Cashier cashier) =>
        commands.RunAsync("session.sign_out", cashier.Actor(clock.Read().Device), _ =>
            (0, Audit(cashier.Session, new JsonObject { ["userId"] = cashier.UserId.ToString() }))
        );

    private Task KeepAsync(StaffMember who, LoginResponse session, string verifier)
    {
        var device = clock.Read().Device;
        return commands.RunAsync("session.sign_in", new Cashier(session).Actor(device), db =>
        {
            HostSessions.Keep(db, register, session);
            var email = who.Email.ToLowerInvariant();
            // An email that moved to somebody else must not meet its old row.
            db.Execute($"DELETE FROM till_staff WHERE org_id = {register.OrgId} AND email = {email} AND user_id <> {who.UserId}");
            db.Execute(
                $"""
                INSERT INTO till_staff (org_id, user_id, email, name, verifier, verified_at, last_session_id)
                VALUES ({register.OrgId}, {who.UserId}, {email}, {session.UserName}, {verifier}, {device}, {session.Id})
                ON CONFLICT (org_id, user_id) DO UPDATE SET email = excluded.email, name = excluded.name,
                  verifier = excluded.verifier, verified_at = excluded.verified_at, attempts = 0, locked_until = NULL,
                  last_session_id = excluded.last_session_id
                """
            );
            return (0, Audit(session, new JsonObject { ["userId"] = who.UserId.ToString(), ["offline"] = false }));
        });
    }

    private readonly SemaphoreSlim _guesses = new(1, 1);

    // Check and count one guess at a time, including the slow PIN comparison off the store thread.
    private async Task<Cashier> OfflineAsync(StaffMember who, string pin, CancellationToken ct)
    {
        await _guesses.WaitAsync(ct);
        try
        {
            return await ContinueAsync(who, pin);
        }
        finally
        {
            _guesses.Release();
        }
    }

    private async Task<Cashier> ContinueAsync(StaffMember who, string pin)
    {
        var (device, server) = clock.Read();
        var known = await store.ReadAsync(db =>
            db.First(
                $"""
                SELECT verifier, attempts, locked_until, last_session_id, name, verified_at FROM till_staff
                WHERE org_id = {register.OrgId} AND user_id = {who.UserId}
                """,
                r =>
                    (
                        Verifier: r.GetString(0),
                        VerifiedAt: r.Time(5),
                        Attempts: r.GetInt32(1),
                        LockedUntil: r.Long(2),
                        Session: r.MaybeId(3) is { } id ? HostSessions.Find(db, id, r.GetString(4)) : null
                    )
            )
        );
        if (
            known.Session is not { } parent
            || known.Verifier.StartsWith("scrypt$", StringComparison.Ordinal)
            || device - known.VerifiedAt > OfflineSession.Window
            || server < parent.IssuedAt.AddMinutes(-1)
        )
        {
            await Task.Run(() => PasswordHash.Verify(PasswordHash.Decoy, pin));
            throw new RuleException("OFFLINE", "Connect to the shop’s server to sign in.");
        }
        var now = device.ToUnixTimeMilliseconds();
        if (known.LockedUntil > now)
            throw new RuleException(
                "SIGN_IN_LOCKED",
                $"Too many attempts. Try again at {DateTimeOffset.FromUnixTimeMilliseconds(known.LockedUntil.Value):HH:mm}."
            );
        if (!await Task.Run(() => PasswordHash.Verify(known.Verifier, pin)))
            await FailAsync(who, known.LockedUntil is null ? known.Attempts + 1 : 1, now);
        var session = parent.ExpiresAt > server ? parent : HostSessions.Renew(parent, server);
        await commands.RunAsync("session.sign_in", new Cashier(session).Actor(device), db =>
        {
            if (session.Id != parent.Id)
                HostSessions.Keep(db, register, session, parent.Id);
            db.Execute(
                $"""
                UPDATE till_staff SET attempts = 0, locked_until = NULL
                WHERE org_id = {register.OrgId} AND user_id = {who.UserId}
                """
            );
            return (0, Audit(session, new JsonObject { ["userId"] = who.UserId.ToString(), ["offline"] = true }));
        });
        return new Cashier(session);
    }

    private async Task FailAsync(StaffMember who, int attempts, long now)
    {
        long? until = attempts >= MostFailures ? now + (long)Lock.TotalMilliseconds : null;
        await commands.RunAsync("session.sign_in.failed", new LocalActor(who.UserId), db =>
        {
            db.Execute(
                $"""
                UPDATE till_staff SET attempts = {attempts}, locked_until = {until}
                WHERE org_id = {register.OrgId} AND user_id = {who.UserId}
                """
            );
            var payload = new JsonObject
            {
                ["userId"] = who.UserId.ToString(),
                ["attempts"] = attempts,
                ["locked"] = until > 0,
            };
            return (0, new LocalAudit(payload));
        });
        throw new RuleException(
            "SIGN_IN",
            until is null ? "That PIN is not right." : "Too many attempts. Try again in 15 minutes."
        );
    }

    private static LocalAudit Audit(LoginResponse session, JsonObject payload)
    {
        payload["sessionId"] = session.Id.ToString();
        return new LocalAudit(payload, "session", session.Id);
    }
}
