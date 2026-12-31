using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Customers;

namespace Shopper.Desktop.Customers;

/// <summary>Finding, adding and correcting customers. All of it works offline; the server hears about it when it can.</summary>
public sealed class LocalCustomers(RegisterFile register, LocalStore store, LocalCommands commands, TillClock clock)
{
    public Task<List<LocalCustomer>> FindAsync(Cashier cashier, string typed)
    {
        cashier.Require(Permissions.ReadCustomers, clock.Read().Server);
        return store.ReadAsync(db => CustomerLookup.Search(db, register.OrgId, typed));
    }

    public Task<LocalCustomer> CreateAsync(Cashier cashier, CustomerFields typed)
    {
        var fields = typed.Checked();
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.WriteCustomers, server);
        return commands.RunAsync("till.customer.create", cashier.Actor(device), db =>
        {
            var id = Guid.CreateVersion7();
            CustomerLookup.Insert(db, register.OrgId, id, fields, 1);
            var change = new CustomerChange(
                register.OrgId,
                cashier.Session.Id,
                at,
                id,
                fields.Name,
                fields.Phone,
                fields.Kind,
                fields.BusinessName,
                fields.Tin
            );
            Queue(db, CustomerEvent.Created, change);
            var audit = new JsonObject { ["customerId"] = id.ToString() };
            return (CustomerLookup.One(db, register.OrgId, id)!, new LocalAudit(audit, "customer", id));
        });
    }

    /// <summary>
    /// Sends only what the cashier changed from what they were shown, so an edit made here does not undo one made in the
    /// office meanwhile.
    /// </summary>
    public Task<LocalCustomer> EditAsync(Cashier cashier, LocalCustomer shown, CustomerFields typed)
    {
        var id = shown.Id;
        var fields = typed.Checked();
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.WriteCustomers, server);
        return commands.RunAsync("till.customer.update", cashier.Actor(device), db =>
        {
            var known = CustomerLookup.One(db, register.OrgId, id) ?? throw Unknown();
            var before = Values(shown.Fields);
            var changes = Values(fields).Where(f => f.Value != before[f.Key]).ToDictionary();
            if (changes.Count > 0)
            {
                CustomerLookup.Insert(db, register.OrgId, id, CustomerLookup.With(known.Fields, changes), known.Version);
                var change = new CustomerChange(register.OrgId, cashier.Session.Id, at, id)
                {
                    BaseVersion = shown.Version,
                    Changes = changes,
                };
                Queue(db, CustomerEvent.Updated, change);
            }
            var audit = new JsonObject
            {
                ["customerId"] = id.ToString(),
                ["fields"] = new JsonArray([.. changes.Keys.Select(k => JsonValue.Create(k))]),
            };
            return (CustomerLookup.One(db, register.OrgId, id)!, new LocalAudit(audit, "customer", id));
        });
    }

    internal static RuleException Unknown() => new("CUSTOMER_UNKNOWN", "This till no longer has that customer. Find them again.");

    private void Queue(SqliteConnection db, string type, CustomerChange change) =>
        db.Execute(
            $"""
            INSERT INTO customer_upload (id, org_id, device_id, customer_id, payload, session_id, created_at)
            VALUES ({Guid.CreateVersion7()}, {register.OrgId}, {register.DeviceId}, {change.Id},
              {JsonSerializer.Serialize(new(CustomerEvent.Version, type, change), ContractsJson.Default.CustomerEvent)},
              {change.SessionId}, {change.OccurredAt})
            """
        );

    private static Dictionary<string, string?> Values(CustomerFields fields) =>
        JsonSerializer
            .SerializeToNode(fields, DomainJson.Default.CustomerFields)!
            .AsObject()
            .ToDictionary(f => f.Key, f => (string?)f.Value);
}
