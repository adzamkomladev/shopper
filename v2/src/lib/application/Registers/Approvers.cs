using Npgsql;
using Shopper.Contracts;
using Shopper.Domain.Access;
using Shopper.Persistence;

namespace Shopper.Application.Registers;

/// <summary>What a register keeps so a manager can approve there by PIN while the shop's connection is down.</summary>
public static class Approvers
{
    public static async Task<ApproverList> AtAsync(NpgsqlConnection db, RegisterScope register, CancellationToken ct)
    {
        var staff = await db.QueryAsync(
            $"""
            SELECT m.user_id FROM member m WHERE m.org_id = {register.OrgId} AND m.deactivated_at IS NULL
              AND (NOT EXISTS (SELECT 1 FROM member_branch b WHERE b.org_id = m.org_id AND b.member_id = m.id)
                OR EXISTS (SELECT 1 FROM member_branch b WHERE b.org_id = m.org_id AND b.member_id = m.id
                  AND b.branch_id = {register.BranchId}))
            """,
            r => r.GetGuid(0),
            ct
        );
        var approvers = await db.QueryAsync(
            $"""
            SELECT u.id, u.name, c.pin_hash, array_agg(DISTINCT p.code) FROM cashier_pin c
            JOIN "user" u ON u.org_id = c.org_id AND u.id = c.user_id
            JOIN member m ON m.org_id = c.org_id AND m.user_id = c.user_id
            JOIN role_permission g ON g.org_id = m.org_id AND g.role_id = m.role_id
            JOIN permission p ON p.org_id = g.org_id AND p.id = g.permission_id AND p.till_allowed
            WHERE c.org_id = {register.OrgId} AND p.code = ANY({Permissions.Approvals}) AND u.id = ANY({staff.ToArray()})
            GROUP BY u.id, u.name, c.pin_hash ORDER BY u.name, u.id
            """,
            r => new Approver(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<string[]>(3)),
            ct
        );
        return new ApproverList(approvers, staff);
    }
}
