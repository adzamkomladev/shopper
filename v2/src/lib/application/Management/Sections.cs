using Npgsql;
using Shopper.Application.Access;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

public sealed partial class ManagementDesk
{
    public async Task<DeskView> ReadAsync(
        CommandContext context,
        string? section,
        string? search,
        string? day,
        int? page,
        CancellationToken ct,
        int? days = null
    )
    {
        if (page is < 0 or > 100000 || search?.Length > 200)
            throw new RuleException("MALFORMED", "Use a shorter search or return to the first page.");
        await using var db = await source.OpenConnectionAsync(ct);
        var access = await OpenAsync(db, context, ct);
        var selected = string.IsNullOrEmpty(section) ? access.Sections[0].Value : section;
        if (selected == "kyb" && access.ReviewOffice && access.Sections.Any(s => s.Value == selected))
            access.Banks = await paystack.SettlementBanksAsync(ct);
        var view = await access.ViewAsync(
            selected,
            search?.Trim() ?? "",
            string.IsNullOrEmpty(day) ? Accra.Day(DateTimeOffset.UtcNow) : Desk.Date(day),
            page ?? 0,
            null,
            ct,
            days ?? 30
        );
        return selected == "billing" && commands.Licence?.ForShop(context.OrgId) is { } licence
            ? view with
            {
                Description = $"{licence.Status} · {view.Description}",
            }
            : view;
    }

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
            texts.Ready && site.LinkSecret is { Length: >= 32 },
            office.Id != Guid.Empty
                && office.Id != org
                && available.Any(s => s.Value == "kyb")
                && await db.FirstAsync(
                    $"""
                    SELECT true FROM member m JOIN role_permission rp ON rp.org_id=m.org_id AND rp.role_id=m.role_id
                    JOIN permission p ON p.org_id=m.org_id AND p.id=rp.permission_id
                    WHERE m.org_id={office.Id} AND m.deactivated_at IS NULL AND p.code={Platform.ConsoleAccess.Review}
                    LIMIT 1
                    """,
                    r => r.GetBoolean(0),
                    ct
                )
        );
    }
}
