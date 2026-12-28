using System.Text.Json.Nodes;
using Shopper.Application.Access;
using Shopper.Application.Registers;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Sales;

/// <summary>
/// Whether the cashier could make this sale when it was made. Offline sales arrive late, so the session is judged at the
/// time of the sale; the powers an offline till must not keep (discount, price override) are also judged now.
/// </summary>
internal static class SaleAuthority
{
    private const string Refused = "INVALID_SESSION";

    private sealed record Session(DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, string[] Permissions, string RoleName);

    public static async Task CheckAsync(
        CommandScope scope,
        RegisterScope register,
        SaleSnapshot sale,
        string proofHash,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        var here = (sale.OrgId, sale.DeviceId, sale.BranchId, sale.StoreId);
        if (here != (register.OrgId, register.DeviceId, register.BranchId, register.StoreId) || sale.Id != sale.LocalId)
            throw new RuleException("SCOPE", "This sale belongs to another register.");
        var session = await SessionAsync(scope, register, sale, proofHash, ct);
        if (
            session is null
            || at < session.IssuedAt
            || at >= session.ExpiresAt
            || !session.Permissions.Contains(Permissions.Sell)
        )
            throw new RuleException(Refused, "The cashier was not signed in to sell on this register at that time.");

        Task<bool> Holds(Guid userId, string code) =>
            Grants.HoldsAsync(scope.Db, scope.OrgId, userId, code, sale.BranchId, at, ct);
        async Task<bool> CashierHolds(string code) => session.Permissions.Contains(code) && await Holds(sale.CashierId, code);

        if (sale.Lines.Any(l => l.Discount > 0) && !await CashierHolds(Permissions.Discount))
            throw new RuleException(Refused, "This cashier may not give discounts.");
        var overrides = sale.Lines.Where(l => l.Override is not null).Select(l => l.Override!.ApproverId).ToList();
        foreach (var approver in overrides.Distinct())
        {
            var allowed = approver is { } manager
                ? await Holds(manager, Permissions.OverridePrice)
                : await CashierHolds(Permissions.OverridePrice);
            if (!allowed)
                throw new RuleException(Refused, "The price change was not approved by someone who may do it.");
        }
        scope.Context = scope.Context with
        {
            Role = session.RoleName,
            ApproverId = overrides.Distinct().Count() == 1 ? overrides[0] : null,
        };
    }

    /// <summary>Which approver, or null for the cashier, changed each overridden price.</summary>
    public static JsonArray OverrideAudit(SaleSnapshot sale) =>
        new([
            .. sale
                .Lines.Where(l => l.Override is not null)
                .Select(l => new JsonObject
                {
                    ["lineId"] = l.Id.ToString(),
                    ["approverId"] = l.Override!.ApproverId?.ToString(),
                }),
        ]);

    /// <summary>The session comes back only while the register's credential, its place and the membership also hold.</summary>
    private static Task<Session?> SessionAsync(
        CommandScope scope,
        RegisterScope register,
        SaleSnapshot sale,
        string proofHash,
        CancellationToken ct
    ) =>
        scope.Db.FirstAsync(
            $"""
            SELECT s.issued_at, s.expires_at, ARRAY(SELECT jsonb_array_elements_text(s.permissions)), s.role_name
            FROM cashier_session s
            JOIN device_credential c ON c.org_id = s.org_id AND c.device_id = s.device_id AND c.revoked_at IS NULL
            JOIN device d ON d.org_id = s.org_id AND d.id = s.device_id
            JOIN branch b ON b.org_id = d.org_id AND b.id = d.branch_id
            JOIN member m ON m.org_id = s.org_id AND m.user_id = s.user_id
            WHERE s.org_id = {scope.OrgId} AND s.id = {sale.SessionId} AND s.device_id = {register.DeviceId}
              AND s.branch_id = {register.BranchId} AND s.user_id = {sale.CashierId} AND s.token_hash = {proofHash}
              AND s.revoked_at IS NULL AND d.branch_id = {register.BranchId} AND b.store_id = {register.StoreId}
            """,
            r => new Session(r.Time(0), r.Time(1), r.GetFieldValue<string[]>(2), r.GetString(3)),
            ct
        );
}
