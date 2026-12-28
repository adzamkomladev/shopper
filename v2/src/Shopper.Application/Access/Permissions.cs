using Npgsql;
using Shopper.Persistence;

namespace Shopper.Application.Access;

/// <summary>Permission codes this server checks. What a role may do is data (role_permission); a role name never decides.</summary>
public static class Permissions
{
    public const string ReadProducts = "product.read";
    public const string WriteProducts = "product.write";
    public const string Sell = "sale.create";
    public const string Discount = "sale.discount";
    public const string OverridePrice = "sale.price_override";
    public const string EnrollDevice = "device.enroll";
    public const string ReadReports = "report.read";
}

public static class Grants
{
    /// <summary>
    /// Whether the member's role holds <paramref name="code"/> now, and the member was active and allowed at the branch at
    /// <paramref name="at"/>. A sale uploaded after someone left still counts if they were there when it was made.
    /// </summary>
    public static async Task<bool> HoldsAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid userId,
        string code,
        Guid? branchId,
        DateTimeOffset at,
        CancellationToken ct
    ) =>
        await db.FirstAsync(
            $"""
            SELECT true FROM member m
            JOIN role_permission rp ON rp.org_id = m.org_id AND rp.role_id = m.role_id
            JOIN permission p ON p.org_id = rp.org_id AND p.id = rp.permission_id
            WHERE m.org_id = {orgId} AND m.user_id = {userId} AND p.code = {code}
              AND (m.deactivated_at IS NULL OR m.deactivated_at > {at})
              AND ({branchId}::uuid IS NULL
                OR NOT EXISTS (SELECT 1 FROM member_branch b WHERE b.org_id = m.org_id AND b.member_id = m.id)
                OR EXISTS (SELECT 1 FROM member_branch b WHERE b.org_id = m.org_id AND b.member_id = m.id
                  AND (b.branch_id = {branchId}::uuid OR b.created_at > {at})))
            LIMIT 1
            """,
            r => r.GetBoolean(0),
            ct
        );

    /// <summary>Everything the member may do now, on the web or (with <paramref name="tillOnly"/>) on a register.</summary>
    public static async Task<List<string>> OfRoleAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid roleId,
        bool tillOnly,
        CancellationToken ct
    ) =>
        await db.QueryAsync(
            $"""
            SELECT p.code FROM role_permission rp
            JOIN permission p ON p.org_id = rp.org_id AND p.id = rp.permission_id
            WHERE rp.org_id = {orgId} AND rp.role_id = {roleId} AND (p.till_allowed OR NOT {tillOnly})
            ORDER BY p.code COLLATE "C"
            """,
            r => r.GetString(0),
            ct
        );

    /// <summary>The branches a member is limited to; empty means every branch.</summary>
    public static Task<List<Guid>> BranchesAsync(NpgsqlConnection db, Guid orgId, Guid userId, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT b.branch_id FROM member_branch b JOIN member m ON m.org_id = b.org_id AND m.id = b.member_id
            WHERE m.org_id = {orgId} AND m.user_id = {userId}
            """,
            r => r.GetGuid(0),
            ct
        );
}
