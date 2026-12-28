using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Setup;

public sealed record DemoPerson(string Name, string Email, string Role, string Password, string Pin);

/// <summary>One small Accra supermarket to try Shopper on, made through the same command pipeline as everything else.</summary>
public sealed class DemoShop(CommandRunner commands, NpgsqlDataSource source)
{
    public static readonly IReadOnlyList<DemoPerson> People =
    [
        new("Ama Owusu", "ama@makola.test", "superadmin", "makola-owner", "2468"),
        new("Yaw Boateng", "yaw@makola.test", "admin", "makola-manager", "1357"),
        new("Efua Mensah", "efua@makola.test", "cashier", "makola-cashier", "1234"),
    ];

    /// <returns>The shop's id, or null when this database already has a shop.</returns>
    public async Task<Guid?> CreateAsync(string appVersion, CancellationToken ct)
    {
        await using (var db = await source.OpenConnectionAsync(ct))
            if (await db.FirstAsync($"SELECT true FROM org LIMIT 1", r => r.GetBoolean(0), ct))
                return null;
        // Hashing is slow on purpose, so it is done before the transaction opens.
        var hashes = People.ToDictionary(
            p => p.Email,
            p => (Password: PasswordHash.Create(p.Password), Pin: PasswordHash.Create(p.Pin))
        );
        var orgId = Guid.CreateVersion7();
        return await commands.RunAsync<Guid?>(
            "org.provision",
            new CommandContext(orgId, appVersion),
            async scope =>
            {
                const string name = "Makola Fresh Market";
                await ShopAsync(scope, name, ct);
                var roles = await Roles.SeedAsync(scope, ct);
                foreach (var person in People)
                    await PersonAsync(scope, person, roles[person.Role], hashes[person.Email], ct);
                await PlacesAsync(scope, ct);
                await ProductsAsync(scope, ct);
                await DemoCustomers.AddAsync(scope, ct);
                return new Outcome<Guid?>(
                    orgId,
                    new AuditDetails(
                        new JsonObject
                        {
                            ["name"] = name,
                            ["orgId"] = orgId.ToString(),
                            ["demo"] = true,
                        }
                    )
                );
            },
            ct
        );
    }

    private static async Task ShopAsync(CommandScope scope, string name, CancellationToken ct)
    {
        await scope.Db.ExecuteAsync(
            $"INSERT INTO org (id, name, slug, vat_registered_from, tin) VALUES ({scope.OrgId}, {name}, 'makola', {new DateOnly(2020, 1, 1)}, 'C0012345678')",
            ct
        );
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO tax_class (org_id, code, name) VALUES
              ({scope.OrgId}, 'standard', 'Standard'), ({scope.OrgId}, 'zero-rated', 'Zero-rated'), ({scope.OrgId}, 'exempt', 'Exempt')
            """,
            ct
        );
        // Ghana's rates from 1 January 2026.
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO tax_rule (org_id, effective_from, vat_bps, nhil_bps, getfund_bps, covid_bps, source) VALUES
              ({scope.OrgId}, {new DateOnly(2026, 1, 1)}, 1500, 250, 250, 0,
               'https://gra.gov.gh/news/portfolio/notice-to-all-vat-registered-taxpayers/')
            """,
            ct
        );
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO barcode_mapping (org_id, prefix, product_start, product_length, value_start, value_length, kind, decimals, unit)
            VALUES ({scope.OrgId}, 20, 2, 5, 7, 5, 'weight', 0, 'g')
            """,
            ct
        );
    }

    private static async Task PersonAsync(
        CommandScope scope,
        DemoPerson person,
        Guid roleId,
        (string Password, string Pin) hash,
        CancellationToken ct
    )
    {
        var id = Guid.CreateVersion7();
        await scope.Db.ExecuteAsync(
            $"""INSERT INTO "user" (id, org_id, email, name, email_verified) VALUES ({id}, {scope.OrgId}, {person.Email}, {person.Name}, true)""",
            ct
        );
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO account (org_id, account_id, provider_id, user_id, password)
            VALUES ({scope.OrgId}, {id.ToString()}, 'credential', {id}, {hash.Password})
            """,
            ct
        );
        await scope.Db.ExecuteAsync(
            $"INSERT INTO member (org_id, organization_id, user_id, role_id) VALUES ({scope.OrgId}, {scope.OrgId}, {id}, {roleId})",
            ct
        );
        await scope.Db.ExecuteAsync(
            $"INSERT INTO cashier_pin (org_id, user_id, pin_hash) VALUES ({scope.OrgId}, {id}, {hash.Pin})",
            ct
        );
    }

    private static async Task PlacesAsync(CommandScope scope, CancellationToken ct)
    {
        var storeId = Guid.CreateVersion7();
        await scope.Db.ExecuteAsync($"INSERT INTO store (id, org_id, name) VALUES ({storeId}, {scope.OrgId}, 'Makola')", ct);
        await scope.Db.ExecuteAsync(
            $"INSERT INTO branch (org_id, store_id, name) VALUES ({scope.OrgId}, {storeId}, 'Makola Junction')",
            ct
        );
    }

    private static async Task ProductsAsync(CommandScope scope, CancellationToken ct)
    {
        var from = IsoTime.Truncate(DateTimeOffset.UtcNow);
        var (skus, names, units) = (Column(p => p.Sku), Column(p => p.Name), Column(p => p.Unit));
        var (classes, codes) = (Column(p => p.TaxClass), Column(p => p.Barcode));
        var prices = DemoCatalogue.Products.Select(p => p.Price).ToArray();
        await scope.Db.ExecuteAsync(
            $"""
            WITH item AS (SELECT uuidv7() AS id, * FROM unnest({skus}, {names}, {units}, {classes}, {codes}, {prices})
                AS t(sku, name, unit, tax, code, amount)),
              made AS (INSERT INTO product (id, org_id, sku, name, base_unit, tax_class_id)
                SELECT i.id, {scope.OrgId}, i.sku, i.name, i.unit, c.id FROM item i
                JOIN tax_class c ON c.org_id = {scope.OrgId} AND c.code = i.tax),
              coded AS (INSERT INTO product_barcode (org_id, product_id, code) SELECT {scope.OrgId}, id, code FROM item)
            INSERT INTO price (org_id, product_id, amount, valid_from, reason)
            SELECT {scope.OrgId}, id, amount, {from}, 'Opening price' FROM item
            """,
            ct
        );
    }

    private static string[] Column(Func<DemoProduct, string> of) => [.. DemoCatalogue.Products.Select(of)];
}
