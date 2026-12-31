using Npgsql;
using Shopper.Application.Access;
using Shopper.Contracts;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

public sealed partial class ManagementDesk
{
    private static readonly (string Key, string Label, string Permission, bool Global)[] Sections =
    [
        ("catalogue", "Catalogue", "product.read", false),
        ("mappings", "Scale labels", "product.read", true),
        ("suppliers", "Suppliers", "product.read", true),
        ("stock", "Stock", "stock.read", false),
        ("records", "Stock records", "stock.read", false),
        ("movements", "Stock movements", "stock.read", false),
        ("valuation", "Stock valuation", "stock.read", false),
        ("takes", "Stocktakes", "stock.read", false),
        ("sheet", "Count sheets", "stock.read", false),
        ("customers", "Customers", "customer.read", false),
        ("ageing", "Credit ageing", "customer.manage", true),
        ("orders", "Orders", "order.read", false),
        ("order-payments", "Order payments", Domain.Access.Permissions.Reconcile, false),
        ("reviews", "Reviews", "review.moderate", false),
        ("staff", "Staff", "user.read", true),
        ("invitations", "Invitations", "user.read", true),
        ("roles", "Roles", "role.read", true),
        ("devices", "Registers", "device.read", false),
        ("settings", "Settings", "store.read", true),
        ("branches", "Branches", "branch.read", false),
        ("online", "Online orders", "store.write", true),
        ("exports", "Exports", "export.run", true),
        ("policies", "Customer settings", "customer.manage", true),
        ("tiers", "Loyalty tiers", "customer.manage", true),
        ("kyc", "Identity checks", "kyc.approve", true),
        ("kyb", "Business verification", "org.kyb.submit", true),
        ("gateways", "Payment provider", "register.settings", true),
        ("billing", "Billing", "billing.manage", true),
        ("reports", "Reports", "report.read", false),
        ("products", "Product sales", "report.read", false),
        ("dead-stock", "Dead stock", "report.read", false),
        ("finance", "Finance", "ledger.read", true),
        ("statements", "Financial statements", "ledger.read", true),
        ("journal", "Journal", "ledger.read", true),
        ("tax", "Tax", "tax.read", true),
        ("returns", "VAT returns", "tax.return", true),
        ("fiscal", "Fiscal documents", "tax.read", false),
        ("audit", "Audit", "audit.read", true),
        ("integrity", "Audit integrity", "audit.read", true),
    ];

    public static bool Available(HashSet<string> permissions, Guid[] branches) =>
        Sections.Any(s => Allows(s.Key, s.Permission, permissions) && (!s.Global || branches.Length == 0));

    private static bool Allows(string key, string permission, IReadOnlyCollection<string> permissions) =>
        permissions.Contains(permission)
        || key == "kyc" && (permissions.Contains("customer.manage") || permissions.Contains("role.write"));

    private async Task<Desk> OpenAsync(NpgsqlConnection db, CommandContext context, CancellationToken ct)
    {
        var org = context.OrgId;
        var actor = context.ActorId ?? throw Desk.Denied();
        var member = await db.FirstAsync(
            $"""
            SELECT r.id,r.name,o.mode FROM member m JOIN role r ON r.org_id=m.org_id AND r.id=m.role_id
            JOIN org o ON o.id=m.org_id WHERE m.org_id={org} AND m.user_id={actor} AND m.deactivated_at IS NULL
            """,
            r => (Id: r.GetGuid(0), Name: r.GetString(1), Mode: r.GetString(2)),
            ct
        );
        if (member.Id == Guid.Empty)
            throw Desk.Denied();
        var permissions = await Grants.OfRoleAsync(db, org, member.Id, context.DeviceId != null, ct);
        var branches = await Grants.BranchesAsync(db, org, actor, ct);
        var unrestricted = branches.Count == 0;
        if (context.BranchId is { } branch)
        {
            if (branches.Count > 0 && !branches.Contains(branch))
                throw Desk.Denied();
            branches = [branch];
        }
        var available = Sections
            .Where(s =>
                Allows(s.Key, s.Permission, permissions)
                && (!s.Global || branches.Count == 0)
                && (s.Key != "online" || site.Origin is null)
                && (member.Mode != "relay" || s.Key == "billing")
            )
            .Select(s => new DeskOption(s.Key, s.Label))
            .ToArray();
        if (available.Length == 0)
            throw Desk.Denied();
        return new Desk(
            db,
            org,
            actor,
            member.Name,
            [.. permissions],
            [.. branches],
            available,
            unrestricted,
            member.Mode == "relay",
            site,
            checkout,
            gateways,
            texts.Ready && site.LinkSecret is { Length: >= 32 }
        );
    }
}
