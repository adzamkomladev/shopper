using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Application.Changes;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

/// <summary>Links a sale to its customer.</summary>
internal static class SaleCustomers
{
    /// <summary>The audit command of a customer first heard of from a sale. The till's own upload of them is then a repeat.</summary>
    public const string CreatedBySale = "customer.sale.create";

    /// <summary>
    /// A till may sell to a customer it has not uploaded yet, so an unknown one is created from the sale. A known one is
    /// never overwritten by it, and one merged away becomes the customer they were merged into. Details that cannot be read
    /// link nobody: a genuine sale is never refused for them.
    /// </summary>
    public static async Task<(Guid? Id, Customer? Created)> LinkAsync(CommandScope scope, SaleSnapshot sale, CancellationToken ct)
    {
        if (sale.Customer is not { } snapshot)
            return default;
        var fields = Readable(snapshot);
        if (fields is not null && await InsertAsync(scope, snapshot.Id, fields, ct) is { } created)
        {
            await scope.AuditAsync(
                CreatedBySale,
                new AuditDetails(new JsonObject { ["id"] = created.Id.ToString(), ["saleId"] = sale.Id.ToString() })
                {
                    Entity = "customer",
                    EntityId = created.Id,
                    After = new JsonObject
                    {
                        ["name"] = created.Name,
                        ["phone"] = created.Phone,
                        ["kind"] = created.Kind,
                        ["tin"] = created.Tin,
                    },
                },
                ct
            );
            return (created.Id, created);
        }
        if (await CustomerReader.FindAsync(scope.Db, scope.OrgId, snapshot.Id, false, ct) is { } known)
            return ((await CustomerReader.WinnerAsync(scope.Db, known, ct)).Id, null);
        // The id is taken, but not in this shop: only a forged sale carries another shop's customer.
        return fields is null
            ? default
            : throw new RuleException("INVALID_REFERENCE", "The customer on this sale is not one of this shop's.");
    }

    /// <returns>Null when the id already exists, here or in another shop.</returns>
    public static async Task<Customer?> InsertAsync(CommandScope scope, Guid id, CustomerFields fields, CancellationToken ct) =>
        await scope.Db.FirstAsync(
            $"""
            INSERT INTO customer (id, org_id, name, phone, kind, business_name, tin, created_device_id)
            VALUES ({id}, {scope.OrgId}, {fields.Name}, {fields.Phone}, {fields.Kind}, {fields.BusinessName}, {fields.Tin},
              {scope.Context.DeviceId})
            ON CONFLICT DO NOTHING
            RETURNING id, org_id, name, phone, kind, business_name, tin, version, archived_at, merged_into_id
            """,
            CustomerReader.Read,
            ct
        );

    /// <summary>Tells every till of the shop. Called last in a command, so the store rows stay locked briefly.</summary>
    public static async Task PublishAsync(CommandScope scope, Customer customer, CancellationToken ct)
    {
        var row = new FeedRow(
            "customer",
            customer.Id,
            "upsert",
            JsonSerializer.SerializeToNode(customer, DomainJson.Default.Customer)!
        );
        await ChangeFeed.RecordAsync(scope, [row], await ChangeFeed.AffectedStoresAsync(scope, null, ct), ct);
        await AccountWakes.ShowAsync(scope, ct);
    }

    private static CustomerFields? Readable(SaleCustomer c)
    {
        try
        {
            return c.Id.Version == 7 ? new CustomerFields(c.Name, c.Phone, c.Kind, c.BusinessName, c.Tin).Checked() : null;
        }
        catch (RuleException)
        {
            return null;
        }
    }
}
