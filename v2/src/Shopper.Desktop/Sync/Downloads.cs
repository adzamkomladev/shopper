using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Customers;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Catalogue;

namespace Shopper.Desktop.Sync;

/// <summary>Where this till has read the shop's change feed up to.</summary>
internal sealed record FeedPosition(string Cursor, bool Started);

/// <summary>Applies what the server changed. A page and the cursor past it commit together, so nothing is skipped or half done.</summary>
internal sealed class Downloads(RegisterFile register, LocalStore store, LocalCommands commands, LocalCatalogue catalogue)
{
    /// <summary>The version of the feed's rows this build reads.</summary>
    public const int Version = 6;

    private static readonly string[] Snapshotted =
    [
        Entities.Product,
        Entities.Price,
        Entities.TaxRule,
        Entities.Label,
        Entities.Settings,
    ];

    /// <summary>A till whose rows came in an older shape starts again from a snapshot.</summary>
    public Task<FeedPosition> PositionAsync() =>
        store.ReadAsync(db =>
            db.First(
                $"""
                SELECT pull_cursor, pull_initialized, reference_version FROM till_state
                WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
                """,
                r => r.GetInt32(1) == 1 && r.GetInt32(2) >= Version ? new FeedPosition(r.GetString(0), true) : null
            ) ?? new FeedPosition("0", false)
        );

    public Task ApplyAsync(PullResponse page) => commands.RunAsync("till.sync.pull", new LocalActor(), db =>
        {
            foreach (var change in page.Changes!)
                Apply(db, change);
            MoveTo(db, page.Cursor!);
            // Sale and stock acknowledgements do not change the quoting data used for the next scan.
            if (page.Changes!.Any(change => Snapshotted.Contains(change.Entity)))
                catalogue.Forget();
            var payload = new JsonObject
            {
                ["cursor"] = page.Cursor,
                ["head"] = page.Head,
                ["count"] = page.Changes!.Count,
            };
            return (0, new LocalAudit(payload));
        });

    /// <param name="marks">What the SDC signed in the part of the feed this snapshot skips.</param>
    public Task ReplaceAsync(SnapshotResponse snapshot, List<JsonElement> marks)
    {
        if (snapshot.OrgId != register.OrgId || snapshot.StoreId != register.StoreId)
            throw new RuleException("SCOPE", "The server sent another shop's catalogue.");
        return commands.RunAsync("till.sync.snapshot", new LocalActor(), db =>
        {
            foreach (var entity in Snapshotted)
                db.Execute($"DELETE FROM reference WHERE org_id = {register.OrgId} AND entity = {entity}");
            ProductLookup.Clear(db, register.OrgId);
            var from = snapshot.Reference;
            foreach (var product in from.Products.Where(p => p.ArchivedAt is null))
            {
                Put(db, Entities.Product, product.Id, JsonSerializer.Serialize(product, DomainJson.Default.Product));
                ProductLookup.Put(db, register.OrgId, product);
            }
            foreach (var price in from.Prices)
                Put(db, Entities.Price, price.Id, JsonSerializer.Serialize(price, DomainJson.Default.Price));
            foreach (var rule in from.TaxRules)
                Put(db, Entities.TaxRule, rule.Id, JsonSerializer.Serialize(rule, DomainJson.Default.TaxRule));
            foreach (var label in from.BarcodeMappings)
                Put(db, Entities.Label, label.Id, JsonSerializer.Serialize(label, DomainJson.Default.LabelMapping));
            CustomerLookup.Replace(db, register.OrgId, from.Customers);
            var settings = JsonSerializer.Serialize(from.Settings, DomainJson.Default.OrgSettings);
            Put(db, Entities.Settings, register.OrgId, settings);
            foreach (var mark in marks)
                FiscalCopy.Apply(db, register.OrgId, mark);
            MoveTo(db, snapshot.Cursor);
            db.Execute(
                $"""
                UPDATE till_state SET reference_version = {snapshot.V}
                WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
                """
            );
            catalogue.Forget();
            return (0, new LocalAudit(new JsonObject { ["cursor"] = snapshot.Cursor, ["products"] = from.Products.Count }));
        });
    }

    /// <summary>A kind of row this build has no use for yet is kept as it came, ready for the build that does.</summary>
    private void Apply(SqliteConnection db, Change change)
    {
        if (change.Entity == Entities.Customer)
        {
            if (change.Op == "delete")
                CustomerLookup.Remove(db, register.OrgId, change.EntityId);
            else
                CustomerLookup.Project(db, register.OrgId, change.Payload.Deserialize(DomainJson.Default.Customer)!);
            return;
        }
        if (change is { Entity: "fiscal-doc", Op: "upsert" })
            FiscalCopy.Apply(db, register.OrgId, change.Payload);
        var product = change is { Entity: Entities.Product, Op: not "delete" }
            ? change.Payload.Deserialize(DomainJson.Default.Product)
            : null;
        if (change.Op == "delete" || product?.ArchivedAt is not null)
            db.Execute(
                $"DELETE FROM reference WHERE org_id = {register.OrgId} AND entity = {change.Entity} AND id = {change.EntityId}"
            );
        else
            Put(db, change.Entity, change.EntityId, change.Payload.GetRawText());
        if (change.Entity == Entities.Product)
            ProductLookup.Remove(db, register.OrgId, change.EntityId);
        if (product is { ArchivedAt: null })
            ProductLookup.Put(db, register.OrgId, product);
    }

    private void Put(SqliteConnection db, string entity, Guid id, string payload) =>
        db.Execute(
            $"""
            INSERT INTO reference (id, org_id, entity, payload) VALUES ({id}, {register.OrgId}, {entity}, {payload})
            ON CONFLICT (org_id, entity, id) DO UPDATE SET payload = excluded.payload
            """
        );

    private void MoveTo(SqliteConnection db, string cursor)
    {
        ReceiptNumbers.EnsureState(db, register);
        db.Execute(
            $"""
            UPDATE till_state SET pull_cursor = {cursor}, pull_initialized = 1
            WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
            """
        );
    }
}
