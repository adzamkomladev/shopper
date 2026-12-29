using Npgsql;
using Shopper.Application.Access;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

public sealed record Manager(Guid Id, string Name);

/// <summary>A manager allowing something at a browser register by typing their own PIN there.</summary>
public static class ManagerPins
{
    /// <summary>The people whose PIN may allow <paramref name="permission"/> at this register's branch.</summary>
    public static Task<List<Manager>> ListAsync(NpgsqlConnection db, Cashier cashier, string permission, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT u.id, u.name FROM member m JOIN "user" u ON u.org_id = m.org_id AND u.id = m.user_id
            JOIN cashier_pin p ON p.org_id = m.org_id AND p.user_id = m.user_id
            JOIN role_permission g ON g.org_id = m.org_id AND g.role_id = m.role_id
            JOIN permission a ON a.org_id = g.org_id AND a.id = g.permission_id AND a.code = {permission}
            WHERE m.org_id = {cashier.OrgId} AND m.deactivated_at IS NULL
              AND (NOT EXISTS (SELECT 1 FROM member_branch b WHERE b.org_id = m.org_id AND b.member_id = m.id)
                OR EXISTS (SELECT 1 FROM member_branch b WHERE b.org_id = m.org_id AND b.member_id = m.id
                  AND b.branch_id = {cashier.Register.BranchId}))
            ORDER BY u.name, u.id
            """,
            r => new Manager(r.GetGuid(0), r.GetString(1)),
            ct
        );

    /// <summary>
    /// The PIN is its own command: a wrong one has to count towards the lock even though nothing else happens. Whether that
    /// person may approve is for the caller, in the transaction that uses the approval.
    /// </summary>
    internal static async Task RequireAsync(
        CommandRunner commands,
        NpgsqlDataSource source,
        string command,
        CommandContext context,
        (Guid Id, string? Pin) manager,
        AuditDetails about,
        CancellationToken ct
    )
    {
        var matches = await Identities.MatchesAsync(source, context.OrgId, manager.Id, manager.Pin ?? "", ct);
        var refused = await commands.RunAsync(
            command,
            context,
            async scope =>
            {
                var (_, wrong) = await Identities.ByPinAsync(scope, manager.Id, matches, ct);
                about.Payload["managerId"] = manager.Id.ToString();
                about.Payload["success"] = wrong is null;
                return new Outcome<SignInRefusal?>(wrong, about);
            },
            ct
        );
        if (refused is not null)
            throw new RuleException("APPROVAL_REFUSED", refused.Message);
    }
}
