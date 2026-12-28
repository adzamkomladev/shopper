using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

/// <summary>Customers as the back office and the browser checkout keep them.</summary>
public sealed class CustomerCommands(CommandRunner commands)
{
    /// <summary>Adding the same customer twice under one id is one customer; other details under that id are refused.</summary>
    public Task<Guid> CreateAsync(CommandContext context, Guid id, CustomerFields typed, CancellationToken ct)
    {
        var fields = typed.Checked();
        return commands.RunAsync(
            "customer.create",
            context,
            async scope =>
            {
                if (!await CreateAsync(scope, id, fields, ct))
                    return new Outcome<Guid>(id, null);
                var after = View(fields);
                var payload = after.DeepClone().AsObject();
                payload["id"] = id.ToString();
                return new Outcome<Guid>(
                    id,
                    new AuditDetails(payload)
                    {
                        Entity = "customer",
                        EntityId = id,
                        After = after,
                    }
                );
            },
            ct
        );
    }

    /// <returns>False when the customer was already there, unchanged.</returns>
    internal static async Task<bool> CreateAsync(CommandScope scope, Guid id, CustomerFields fields, CancellationToken ct)
    {
        if (await SaleCustomers.InsertAsync(scope, id, fields, ct) is { } created)
        {
            await SaleCustomers.PublishAsync(scope, created, ct);
            return true;
        }
        var saved = await CustomerReader.FindAsync(scope.Db, scope.OrgId, id, false, ct);
        // Once edited, what was first typed is gone, so a repeat is taken as the same customer.
        return saved is not null && (saved.Version > 1 || saved.Fields == fields)
            ? false
            : throw new RuleException("CONFLICT", "A different customer already has this identity.");
    }

    public Task<Customer> UpdateAsync(CommandContext context, Guid id, CustomerFields typed, CancellationToken ct)
    {
        var fields = typed.Checked();
        return commands.RunAsync(
            "customer.update",
            context,
            async scope =>
            {
                var before = await CustomerReader.RequireAsync(scope.Db, scope.OrgId, id, true, ct);
                if (before.Fields == fields)
                    return new Outcome<Customer>(before, null);
                var after = await WriteAsync(scope, before, fields, ct);
                var payload = new JsonObject
                {
                    ["id"] = id.ToString(),
                    ["version"] = after.Version,
                    ["changed"] = Changed(before.Fields, after.Fields),
                    ["before"] = View(before.Fields),
                    ["after"] = View(after.Fields),
                };
                return new Outcome<Customer>(
                    after,
                    new AuditDetails(payload)
                    {
                        Entity = "customer",
                        EntityId = id,
                        Before = View(before.Fields),
                        After = View(after.Fields),
                    }
                );
            },
            ct
        );
    }

    internal static async Task<Customer> WriteAsync(
        CommandScope scope,
        Customer before,
        CustomerFields fields,
        CancellationToken ct
    )
    {
        // Consent to show receipts online was given for the old number, not a new one.
        var after = await scope.Db.FirstAsync(
            $"""
            UPDATE customer SET name = {fields.Name}, phone = {fields.Phone}, kind = {fields.Kind},
              business_name = {fields.BusinessName}, tin = {fields.Tin},
              online_shared_at = CASE WHEN phone = {fields.Phone} THEN online_shared_at END,
              version = version + 1, updated_at = now()
            WHERE org_id = {scope.OrgId} AND id = {before.Id}
            RETURNING id, org_id, name, phone, kind, business_name, tin, version, archived_at, merged_into_id
            """,
            CustomerReader.Read,
            ct
        );
        await SaleCustomers.PublishAsync(scope, after!, ct);
        return after!;
    }

    /// <summary>Takes a customer off the tills. Refused while they owe, are owed, hold points or have a payment half made.</summary>
    public Task<bool> ArchiveAsync(CommandContext context, Guid id, CancellationToken ct) =>
        SetArchivedAsync(
            "customer.archive",
            context,
            id,
            true,
            async scope =>
            {
                var (customer, account) = await CustomerReader.AccountAsync(scope.Db, scope.OrgId, id, ct, hold: true);
                if (account.Balance != 0)
                    throw new RuleException("BALANCE_NOT_ZERO", $"Settle {customer.Name}'s account first.");
                if (account.Points != 0)
                    throw new RuleException("POINTS_NOT_ZERO", $"{customer.Name} still has points to spend.");
                var open = await scope.Db.FirstAsync(
                    $"SELECT true FROM account_hold WHERE org_id = {scope.OrgId} AND customer_id = {id} AND status = 'held' LIMIT 1",
                    r => r.GetBoolean(0),
                    ct
                );
                if (open)
                    throw new RuleException("HOLDS_OPEN", $"A till is taking a payment from {customer.Name}'s account.");
            },
            ct
        );

    public Task<bool> RestoreAsync(CommandContext context, Guid id, CancellationToken ct) =>
        SetArchivedAsync("customer.unarchive", context, id, false, _ => Task.CompletedTask, ct);

    private Task<bool> SetArchivedAsync(
        string name,
        CommandContext context,
        Guid id,
        bool archived,
        Func<CommandScope, Task> check,
        CancellationToken ct
    ) =>
        commands.RunAsync(
            name,
            context,
            async scope =>
            {
                var current = await CustomerReader.RequireAsync(scope.Db, scope.OrgId, id, true, ct);
                if (current.MergedIntoId is not null)
                    throw new RuleException("MERGED", "This customer was merged into another.");
                if (current.ArchivedAt is not null == archived)
                    return new Outcome<bool>(false, null);
                await check(scope);
                var saved = await scope.Db.FirstAsync(
                    $"""
                    UPDATE customer SET archived_at = CASE WHEN {archived} THEN now() END, version = version + 1, updated_at = now()
                    WHERE org_id = {scope.OrgId} AND id = {id}
                    RETURNING id, org_id, name, phone, kind, business_name, tin, version, archived_at, merged_into_id
                    """,
                    CustomerReader.Read,
                    ct
                );
                await SaleCustomers.PublishAsync(scope, saved!, ct);
                await AccountWakes.OneAsync(scope, id, ct);
                var audit = new AuditDetails(new JsonObject { ["id"] = id.ToString() }) { Entity = "customer", EntityId = id };
                return new Outcome<bool>(true, audit);
            },
            ct
        );

    /// <summary>The names of the fields an edit changed. The log masks their values, which would hide some changes.</summary>
    internal static JsonArray Changed(CustomerFields before, CustomerFields after)
    {
        var (from, to) = (View(before), View(after));
        return new([.. to.Where(f => !JsonNode.DeepEquals(f.Value, from[f.Key])).Select(f => JsonValue.Create(f.Key))]);
    }

    internal static JsonObject View(CustomerFields fields) =>
        JsonSerializer.SerializeToNode(fields, DomainJson.Default.CustomerFields)!.AsObject();
}
