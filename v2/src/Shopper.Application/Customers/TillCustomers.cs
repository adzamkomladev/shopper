using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Application.Access;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Customers;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

/// <summary>
/// Customers added or edited on a till, perhaps hours ago and offline. Two people editing one customer is never an error:
/// each field keeps whichever change was made last.
/// </summary>
public sealed class TillCustomers(CommandRunner commands)
{
    private const string CreateCommand = "customer.till.create";
    private const string UpdateCommand = "customer.till.update";

    public Task<AcceptedCustomer> AcceptAsync(
        RegisterScope register,
        CustomerEvent upload,
        string proof,
        Guid requestId,
        string appVersion,
        CancellationToken ct
    )
    {
        var change = upload.Customer;
        var now = DateTimeOffset.UtcNow;
        // shortcut: a till whose clock runs ahead of its last handshake can win over a later edit; use a server offset then.
        var at = IsoTime.Truncate(change.OccurredAt < now ? change.OccurredAt : now);
        var context = register.Context(appVersion) with { DeviceTime = at };
        var valid = upload.V == CustomerEvent.Version && change.Id.Version == 7;
        return upload.Type switch
        {
            CustomerEvent.Created when valid && change is { BaseVersion: null, Changes: null } => commands.RunAsync(
                CreateCommand,
                context,
                scope => CreateAsync(scope, register, change, proof, requestId, at, ct),
                ct
            ),
            CustomerEvent.Updated when valid && change is { BaseVersion: >= 1, Changes.Count: > 0, Name: null } =>
                commands.RunAsync(
                    UpdateCommand,
                    context,
                    scope => UpdateAsync(scope, register, change, proof, requestId, at, ct),
                    ct
                ),
            _ => throw new RuleException("INVALID_EVENT", "Invalid customer event"),
        };
    }

    private static async Task<Outcome<AcceptedCustomer>> CreateAsync(
        CommandScope scope,
        RegisterScope register,
        CustomerChange change,
        string proof,
        Guid requestId,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        await AuthorizeAsync(scope, register, change, proof, at, ct);
        // A sale from this till may have created them already, from the details as they stood when it sold.
        var noted = await scope.Db.FirstAsync(
            $"""
            SELECT command FROM audit_log WHERE org_id = {scope.OrgId}
              AND command IN ({SaleCustomers.CreatedBySale}, {CreateCommand})
              AND entity_id = {change.Id} AND device_id = {register.DeviceId} ORDER BY command LIMIT 1
            """,
            r => r.GetString(0),
            ct
        );
        var typed = new CustomerFields(
            change.Name ?? "",
            change.Phone ?? "",
            change.Kind ?? CustomerKinds.Individual,
            change.BusinessName,
            change.Tin
        );
        if (noted != SaleCustomers.CreatedBySale)
            await CustomerCommands.CreateAsync(scope, change.Id, typed.Checked(), ct);
        var audit = new JsonObject { ["id"] = change.Id.ToString(), ["requestId"] = requestId.ToString() };
        // The handshake counts these rows for each till, so one is due even when another till's sale made the customer.
        return new Outcome<AcceptedCustomer>(
            await AnswerAsync(scope, change.Id, ct),
            noted is null ? new AuditDetails(audit) { Entity = "customer", EntityId = change.Id } : null
        );
    }

    private static async Task<Outcome<AcceptedCustomer>> UpdateAsync(
        CommandScope scope,
        RegisterScope register,
        CustomerChange change,
        string proof,
        Guid requestId,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        await AuthorizeAsync(scope, register, change, proof, at, ct);
        var done = await scope.Db.FirstAsync(
            $"""
            SELECT true FROM audit_log WHERE org_id = {scope.OrgId} AND command = {UpdateCommand} AND entity_id = {change.Id}
              AND payload->>'requestId' = {requestId.ToString()} LIMIT 1
            """,
            r => r.GetBoolean(0),
            ct
        );
        if (done)
            return new Outcome<AcceptedCustomer>(await AnswerAsync(scope, change.Id, ct), null);
        var current = await CustomerReader.RequireAsync(scope.Db, scope.OrgId, change.Id, true, ct);
        if (current.MergedIntoId is not null)
            throw new RuleException("MERGED", $"{current.Name} was merged into another customer.");
        if (current.ArchivedAt is not null)
            throw new RuleException("ARCHIVED", $"{current.Name} is archived.");
        var applied = await CustomerEdits.StillNewestAsync(scope, change, current.Version, at, ct);
        var (before, after) = (CustomerCommands.View(current.Fields), CustomerCommands.View(current.Fields));
        foreach (var (field, value) in applied)
            after[field] = after.ContainsKey(field) ? value : throw new RuleException("INVALID_EVENT", "Invalid customer event");
        var fields = Fields(after).Checked();
        var saved = applied.Count > 0 ? await CustomerCommands.WriteAsync(scope, current, fields, ct) : current;
        var audit = new JsonObject
        {
            ["id"] = change.Id.ToString(),
            ["requestId"] = requestId.ToString(),
            ["occurredAt"] = IsoTime.Format(at),
            ["baseVersion"] = change.BaseVersion,
            ["currentVersion"] = current.Version,
            ["version"] = saved.Version,
            ["changed"] = CustomerCommands.Changed(current.Fields, saved.Fields),
            ["applied"] = new JsonArray([.. applied.Keys.Select(k => (JsonNode)k)]),
            ["skipped"] = new JsonArray([.. change.Changes!.Keys.Except(applied.Keys).Select(k => (JsonNode)k)]),
        };
        return new Outcome<AcceptedCustomer>(
            new AcceptedCustomer(saved.Id, saved.Version, saved),
            new AuditDetails(audit)
            {
                Entity = "customer",
                EntityId = change.Id,
                Before = before,
                After = CustomerCommands.View(saved.Fields),
            }
        );
    }

    private static CustomerFields Fields(JsonObject view)
    {
        try
        {
            return view.Deserialize(DomainJson.Default.CustomerFields)!;
        }
        catch (JsonException)
        {
            throw new RuleException("INVALID_EVENT", "Invalid customer event");
        }
    }

    private static Task AuthorizeAsync(
        CommandScope scope,
        RegisterScope register,
        CustomerChange change,
        string proof,
        DateTimeOffset at,
        CancellationToken ct
    ) =>
        CashierSessions.RequireAsync(
            scope,
            register,
            (change.OrgId, change.SessionId),
            proof,
            Permissions.WriteCustomers,
            at,
            ct
        );

    private static async Task<AcceptedCustomer> AnswerAsync(CommandScope scope, Guid id, CancellationToken ct)
    {
        var saved = await CustomerReader.RequireAsync(scope.Db, scope.OrgId, id, false, ct);
        return new AcceptedCustomer(saved.Id, saved.Version, saved);
    }
}
