using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Selling;

public sealed partial class Counter
{
    public async Task<BasketView> AdjustAsync(
        Cashier cashier,
        BasketView shown,
        LineAdjustment adjustment,
        Guid? manager = null,
        string? pin = null
    )
    {
        if (manager is { } approver)
        {
            if (adjustment.Permission != Permissions.OverridePrice)
                throw new RuleException("FORBIDDEN", "A manager PIN cannot approve this discount.");
            await approvals.ApproveAsync(cashier, approver, pin ?? "", Permissions.OverridePrice);
        }
        else
            cashier.Require(adjustment.Permission, clock.Read().Server);

        var command = adjustment.Reason is null ? "till.draft.discount" : "till.draft.price";
        return await EditAsync(
            cashier,
            command,
            (db, at, lines) =>
            {
                RequireOpen(db, cashier, shown);
                var change = adjustment.Apply(lines, catalogue.References(db), register.BranchId, at, manager);
                return (adjustment.LineId, change);
            },
            manager
        );
    }
}
