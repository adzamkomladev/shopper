using System.Text.Json.Nodes;
using Shopper.Application.Access;
using Shopper.Application.Registers;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Sales;

/// <summary>
/// Whether the cashier could make this sale when it was made. Offline sales arrive late, so the session is judged at the
/// time of the sale; the powers an offline till must not keep (discount, price override) are also judged now.
/// </summary>
internal static class SaleAuthority
{
    private const string Refused = "INVALID_SESSION";

    public static async Task CheckAsync(
        CommandScope scope,
        RegisterScope register,
        SaleSnapshot sale,
        string proof,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        var here = (sale.OrgId, sale.DeviceId, sale.BranchId, sale.StoreId);
        if (here != (register.OrgId, register.DeviceId, register.BranchId, register.StoreId) || sale.Id != sale.LocalId)
            throw new RuleException("SCOPE", "This sale belongs to another register.");
        var session = await CashierSessions.FindAsync(scope.Db, register, sale.SessionId, proof, ct);
        if (session is null || session.UserId != sale.CashierId || !session.Allows(Permissions.Sell, at))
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
}
