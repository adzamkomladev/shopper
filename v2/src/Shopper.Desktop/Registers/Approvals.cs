using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;

namespace Shopper.Desktop.Registers;

public sealed record Manager(Guid Id, string Name);

/// <summary>
/// A manager allowing something at the till with their own PIN, online or not. Five wrong PINs lock them for a quarter
/// of an hour, and a list the server has not refreshed for a week approves nothing.
/// </summary>
public sealed class Approvals(RegisterFile register, LocalStore store, LocalCommands commands, TillClock clock)
{
    private const int MostFailures = 5;
    private static readonly TimeSpan Lock = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(7);

    /// <summary>One guess at a time, so two at once cannot both read the same count.</summary>
    private readonly SemaphoreSlim _guess = new(1);

    private sealed record Known(
        Guid Id,
        string Name,
        string Hash,
        List<string> Permissions,
        int Attempts,
        long? LockedUntil,
        DateTimeOffset RefreshedAt
    );

    public async Task<List<Manager>> ManagersAsync(string permission)
    {
        var now = clock.Read().Device;
        return
        [
            .. (await KnownAsync())
                .Where(k => k.Permissions.Contains(permission) && now - k.RefreshedAt < Fresh)
                .Select(k => new Manager(k.Id, k.Name)),
        ];
    }

    /// <returns>The manager's id, once their PIN matched.</returns>
    public async Task<Guid> ApproveAsync(Cashier cashier, Guid managerId, string pin, string permission)
    {
        await _guess.WaitAsync();
        try
        {
            var known = (await KnownAsync()).Find(k => k.Id == managerId && k.Permissions.Contains(permission))
                ?? throw new RuleException("APPROVAL_FORBIDDEN", "This person cannot approve that.");
            var device = clock.Read().Device;
            if (device - known.RefreshedAt >= Fresh)
                throw new RuleException("APPROVAL_OFFLINE", "Connect this till to the shop's server before approving.");
            var now = device.ToUnixTimeMilliseconds();
            if (known.LockedUntil > now)
                throw new RuleException("APPROVAL_LOCKED", $"Too many wrong PINs for {known.Name}. Try again in 15 minutes.");
            if (await Task.Run(() => PasswordHash.Verify(known.Hash, pin)))
            {
                if (known.Attempts > 0)
                    await CountAsync(cashier, managerId, 0, null);
                return managerId;
            }
            var attempts = (known.LockedUntil is null ? known.Attempts : 0) + 1;
            var locked = attempts >= MostFailures;
            await CountAsync(cashier, managerId, attempts, locked ? now + (long)Lock.TotalMilliseconds : null);
            throw locked
                ? new RuleException("APPROVAL_LOCKED", $"Too many wrong PINs for {known.Name}. Try again in 15 minutes.")
                : new RuleException("APPROVAL_INVALID", $"That is not {known.Name}'s PIN.");
        }
        finally
        {
            _guess.Release();
        }
    }

    /// <summary>
    /// Takes the server's list in place of this till's. Somebody keeps their count of wrong PINs unless the PIN changed,
    /// and whoever left the shop can no longer sign in here offline.
    /// </summary>
    internal Task ReplaceAsync(ApproverList list) => commands.RunAsync("till.approvers.refresh", new LocalActor(), db =>
        {
            var at = clock.Read().Device;
            var ids = JsonSerializer.Serialize(
                [.. list.Approvers.Select(a => a.UserId.ToString())],
                LocalJson.Default.ListString
            );
            db.Execute(
                $"""
                DELETE FROM till_approver WHERE org_id = {register.OrgId} AND user_id NOT IN (SELECT value FROM json_each({ids}))
                """
            );
            foreach (var one in list.Approvers)
                db.Execute(
                    $"""
                    INSERT INTO till_approver (org_id, user_id, name, pin_hash, permissions, refreshed_at)
                    VALUES ({register.OrgId}, {one.UserId}, {one.Name}, {one.PinHash},
                      {JsonSerializer.Serialize([.. one.Permissions], LocalJson.Default.ListString)}, {at})
                    ON CONFLICT (org_id, user_id) DO UPDATE SET name = excluded.name, permissions = excluded.permissions,
                      refreshed_at = excluded.refreshed_at, pin_hash = excluded.pin_hash,
                      attempts = iif(pin_hash = excluded.pin_hash, attempts, 0),
                      locked_until = iif(pin_hash = excluded.pin_hash, locked_until, NULL)
                    """
                );
            var staff = JsonSerializer.Serialize([.. list.Staff.Select(id => id.ToString())], LocalJson.Default.ListString);
            db.Execute(
                $"DELETE FROM till_staff WHERE org_id = {register.OrgId} AND user_id NOT IN (SELECT value FROM json_each({staff}))"
            );
            var users = new JsonArray([.. list.Approvers.Select(a => JsonValue.Create(a.UserId.ToString()))]);
            return (0, new LocalAudit(new JsonObject { ["count"] = list.Approvers.Count, ["userIds"] = users }));
        });

    private Task CountAsync(Cashier cashier, Guid managerId, int attempts, long? lockedUntil) =>
        commands.RunAsync(attempts == 0 ? "approval.reset" : "approval.failed", cashier.Actor(clock.Read().Device), db =>
        {
            db.Execute(
                $"""
                UPDATE till_approver SET attempts = {attempts}, locked_until = {lockedUntil}
                WHERE org_id = {register.OrgId} AND user_id = {managerId}
                """
            );
            var audit = new JsonObject { ["approverId"] = managerId.ToString() };
            if (attempts > 0)
                (audit["attempts"], audit["locked"]) = (attempts, lockedUntil is not null);
            return (0, new LocalAudit(audit));
        });

    private Task<List<Known>> KnownAsync() =>
        store.ReadAsync(db =>
            db.Query(
                $"""
                SELECT user_id, name, pin_hash, permissions, attempts, locked_until, refreshed_at FROM till_approver
                WHERE org_id = {register.OrgId} ORDER BY name, user_id
                """,
                r => new Known(
                    r.Id(0),
                    r.GetString(1),
                    r.GetString(2),
                    JsonSerializer.Deserialize(r.GetString(3), LocalJson.Default.ListString)!,
                    r.GetInt32(4),
                    r.Long(5),
                    r.Time(6)
                )
            )
        );
}
