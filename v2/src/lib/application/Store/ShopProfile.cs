using System.Net.Mail;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Orders;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Store;

public sealed record ProfileForm(string? Name, string? Email);

public sealed record AddressForm(
    string? Label,
    string? Line1,
    string? Area,
    string? City,
    string? Phone,
    bool IsDefault,
    string? Landmark = null,
    Guid? Id = null
);

public sealed record ShopProfile(string Phone, string? Name, string? Email, List<AddressForm> Addresses)
{
    public static async Task<ShopProfile> ReadAsync(NpgsqlConnection db, Guid org, ShopSession who, CancellationToken ct)
    {
        var person = await db.FirstAsync(
            $"SELECT name,email FROM shop_account WHERE org_id={org} AND id={who.Account}",
            r => (Name: r.Text(0), Email: r.Text(1)),
            ct
        );
        var addresses = await db.QueryAsync(
            $"""
            SELECT label,line1,area,city,landmark,phone,is_default,id FROM shop_address
            WHERE org_id={org} AND account_id={who.Account} ORDER BY is_default DESC,created_at,id
            """,
            r => new AddressForm(
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(5),
                r.GetBoolean(6),
                r.Text(4),
                r.GetGuid(7)
            ),
            ct
        );
        return new ShopProfile(who.Phone, person.Name, person.Email, addresses);
    }
}

public sealed class ProfileEdits(CommandRunner commands)
{
    public Task SaveAsync(CommandContext context, ShopSession who, ProfileForm form, CancellationToken ct)
    {
        var name = string.IsNullOrWhiteSpace(form.Name) ? null : form.Name.Trim();
        var email = string.IsNullOrWhiteSpace(form.Email) ? null : form.Email.Trim().ToLowerInvariant();
        if (
            name is { Length: > 80 }
            || email is { Length: > 254 }
            || email is not null && (!MailAddress.TryCreate(email, out var parsed) || parsed.Address != email)
        )
            throw new RuleException("CONTACT", "Check the name and email address.");
        return commands.RunAsync(
            "shop.account.save",
            context,
            async scope =>
            {
                await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE shop_account SET name={name},email={email},updated_at=now()
                    WHERE org_id={scope.OrgId} AND id={who.Account}
                    """,
                    ct
                );
                return Saved(who, null);
            },
            ct
        );
    }

    public Task AddressAsync(CommandContext context, ShopSession who, AddressForm form, CancellationToken ct)
    {
        var phone = CustomerFields.NormalPhone(form.Phone) ?? throw new RuleException("CONTACT", "Enter a Ghana phone number.");
        var label = form.Label?.Trim();
        if (label is not { Length: > 0 and <= 40 })
            throw new RuleException("ADDRESS", "Name the address, for example Home.");
        var address = OrderRequest.Where(new DeliveryAddress(form.Line1 ?? "", form.Area ?? "", form.City ?? "", form.Landmark));
        return commands.RunAsync(
            "shop.address.save",
            context,
            async scope =>
            {
                var existing = await scope.Db.QueryAsync(
                    $"""
                    SELECT id FROM shop_address WHERE org_id={scope.OrgId} AND account_id={who.Account}
                    ORDER BY is_default DESC,created_at,id
                    """,
                    r => r.GetGuid(0),
                    ct
                );
                if (form.Id is { } edit && !existing.Contains(edit))
                    throw new RuleException("NOT_FOUND", "Address not found.");
                var primary = existing.Count == 0 || form.IsDefault || form.Id == existing[0];
                if (primary && existing.Count > 0 && form.Id != existing[0])
                    await scope.Db.ExecuteAsync(
                        $"""
                        UPDATE shop_address SET is_default=false,updated_at=now()
                        WHERE org_id={scope.OrgId} AND account_id={who.Account} AND is_default
                        """,
                        ct
                    );
                var id = form.Id ?? Guid.CreateVersion7();
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO shop_address(id,org_id,account_id,label,line1,area,city,landmark,phone,is_default)
                    VALUES ({id},{scope.OrgId},{who.Account},{label},{address.Line1},{address.Area},{address.City},{address.Landmark},{phone},{primary})
                    ON CONFLICT(id) DO UPDATE SET label=excluded.label,line1=excluded.line1,area=excluded.area,city=excluded.city,
                      landmark=excluded.landmark,phone=excluded.phone,is_default=excluded.is_default,updated_at=now()
                    WHERE shop_address.org_id=excluded.org_id AND shop_address.account_id=excluded.account_id
                    """,
                    ct
                );
                return Saved(who, id);
            },
            ct
        );
    }

    public Task RemoveAsync(CommandContext context, ShopSession who, Guid id, CancellationToken ct) =>
        commands.RunAsync(
            "shop.address.delete",
            context,
            async scope =>
            {
                var primary = await scope.Db.FirstAsync(
                    $"""
                    DELETE FROM shop_address WHERE org_id={scope.OrgId} AND account_id={who.Account} AND id={id} RETURNING is_default
                    """,
                    r => (bool?)r.GetBoolean(0),
                    ct
                ) ?? throw new RuleException("NOT_FOUND", "Address not found.");
                if (primary)
                    await scope.Db.ExecuteAsync(
                        $"""
                        UPDATE shop_address SET is_default=true,updated_at=now() WHERE org_id={scope.OrgId} AND id=(
                            SELECT id FROM shop_address WHERE org_id={scope.OrgId} AND account_id={who.Account} ORDER BY created_at,id LIMIT 1)
                        """,
                        ct
                    );
                return Saved(who, id);
            },
            ct
        );

    private static Outcome<bool> Saved(ShopSession who, Guid? id) =>
        new(true, new AuditDetails(new JsonObject { ["accountId"] = who.Account.ToString(), ["addressId"] = id?.ToString() }));
}
