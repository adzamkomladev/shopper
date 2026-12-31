using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Setup;

/// <summary>What a new shop's roles start with. After that roles are rows the owner edits, and code only asks for permissions.</summary>
internal static class Roles
{
    private const string Owner = "superadmin";

    private static readonly string[] Everything =
    [
        .. "sale.create sale.discount sale.void sale.price_override payment.momo payment.reconcile refund.approve".Split(' '),
        .. "refund.request shift.read shift.write shift.approve stock.read stock.write product.read product.write".Split(' '),
        .. "product.propose tax.read tax.write tax.return report.read ledger.read ledger.write ledger.lock audit.read".Split(' '),
        .. "user.read role.read device.read user.write role.write store.read store.write branch.read branch.write".Split(' '),
        .. "device.enroll device.revoke cashier.pin.assign register.settings customer.read customer.write".Split(' '),
        .. "customer.manage kyc.approve billing.manage org.kyb.submit staff.unlock order.read order.fulfil".Split(' '),
        .. "review.moderate export.run migration.run".Split(' '),
    ];

    private static readonly string[] OnRegisters =
    [
        .. "product.read sale.create sale.discount sale.void sale.price_override payment.momo refund.approve".Split(' '),
        .. "refund.request shift.read shift.write shift.approve register.settings report.read stock.read stock.write".Split(' '),
        .. "customer.read customer.write staff.unlock order.read order.fulfil product.write".Split(' '),
    ];

    private static readonly string[] OwnerOnly = ["tax.write", "billing.manage", "migration.run"];

    private static readonly string[] Cashier =
    [
        .. "product.read sale.create payment.momo refund.request shift.read shift.write".Split(' '),
        .. "customer.read customer.write order.read order.fulfil".Split(' '),
    ];

    /// <returns>Each role's id by name.</returns>
    public static async Task<Dictionary<string, Guid>> SeedAsync(CommandScope scope, CancellationToken ct)
    {
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO permission (org_id, code, till_allowed)
            SELECT {scope.OrgId}, code, code = ANY({OnRegisters}) FROM unnest({Everything}) AS code
            """,
            ct
        );
        var admin = Everything
            .Except(OwnerOnly)
            .Where(c => !c.StartsWith("store.", StringComparison.Ordinal) && !c.StartsWith("branch.", StringComparison.Ordinal));
        var roles = new Dictionary<string, string[]>
        {
            [Owner] = Everything,
            ["admin"] = [.. admin],
            ["cashier"] = Cashier,
        };
        var ids = new Dictionary<string, Guid>();
        foreach (var (name, codes) in roles)
        {
            ids[name] = Guid.CreateVersion7();
            await scope.Db.ExecuteAsync(
                $"INSERT INTO role (id, org_id, name, protected_owner) VALUES ({ids[name]}, {scope.OrgId}, {name}, {name == Owner})",
                ct
            );
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO role_permission (org_id, role_id, permission_id)
                SELECT {scope.OrgId}, {ids[name]}, id FROM permission WHERE org_id = {scope.OrgId} AND code = ANY({codes})
                """,
                ct
            );
        }
        return ids;
    }
}
