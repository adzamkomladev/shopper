using System.Text.Json.Nodes;
using Shopper.Application.Access;
using Shopper.Application.Verification;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Setup;

internal static class Provision
{
    internal static async Task<Identity> CreateAsync(CommandScope scope, Candidate shop, string hash, CancellationToken ct)
    {
        var box = shop.Offer == "box";
        var id = scope.OrgId;
        if (
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO org (id,name,slug,mode) VALUES ({id},{shop.ShopName},{shop.ShopCode},{(box ? "relay" : "full")})
                ON CONFLICT (slug) DO NOTHING
                """,
                ct
            ) == 0
        )
            throw new RuleException("CODE_TAKEN", "Another shop uses this code. Choose another.");
        scope.Registration = false;
        var roles = await Roles.SeedAsync(scope, ct);
        var owner = await MemberAsync(scope, shop.Name, shop.Email, roles["superadmin"], hash, ct);
        if (!box)
        {
            await DefaultsAsync(scope, ct);
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO subscription (org_id,billing_day,next_invoice_on)
                VALUES ({id},least(28,extract(day FROM current_date)::integer),(current_date + interval '1 month')::date)
                """,
                ct
            );
            await Billing.BillingSchedule.StartAsync(scope, ct);
            await scope.Db.ExecuteAsync($"INSERT INTO onboarding (org_id) VALUES ({id})", ct);
        }
        await scope.AuditAsync(
            "org.provision",
            new AuditDetails(new JsonObject { ["offer"] = shop.Offer, ["ownerId"] = owner.ToString() }),
            ct
        );
        scope.Registration = true;
        return new Identity(id, owner, shop.Name, roles["superadmin"], "superadmin");
    }

    internal static async Task<Guid> MemberAsync(
        CommandScope scope,
        string name,
        string email,
        Guid roleId,
        string password,
        CancellationToken ct
    )
    {
        var id = Guid.CreateVersion7();
        await scope.Db.ExecuteAsync(
            $"""INSERT INTO "user" (id, org_id, email, name, email_verified) VALUES ({id}, {scope.OrgId}, {email}, {name}, true)""",
            ct
        );
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO account (org_id, account_id, provider_id, user_id, password)
            VALUES ({scope.OrgId}, {id.ToString()}, 'credential', {id}, {password})
            """,
            ct
        );
        await scope.Db.ExecuteAsync(
            $"INSERT INTO member (org_id, organization_id, user_id, role_id) VALUES ({scope.OrgId}, {scope.OrgId}, {id}, {roleId})",
            ct
        );
        return id;
    }

    internal static async Task DefaultsAsync(CommandScope scope, CancellationToken ct)
    {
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
}
