using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Platform;

public sealed record PlatformOffice(Guid Id);

/// <summary>Route permissions alone cannot distinguish a shop's owner from a member of Shopper staff.</summary>
public sealed class ConsoleAccess(PlatformOffice office, NpgsqlDataSource source, CommandRunner commands)
{
    public const string Read = "platform.tenant.read";
    public const string Update = "platform.tenant.update";
    public const string Review = "platform.kyb.review";

    public bool Permitted(Guid org, HashSet<string> permissions, string permission) =>
        org != Guid.Empty && org == office.Id && permissions.Contains(permission);

    internal async Task<Guid> FindAsync(string slug, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.FirstAsync($"SELECT id FROM org WHERE slug={slug} AND id<>{office.Id}", r => r.GetGuid(0), ct);
    }

    /// <summary>Acquire the shop and then the operator's own chain. Neither chain ever names an actor from another tenant.</summary>
    internal async Task ChangeAsync(
        CommandContext staff,
        string slug,
        string permission,
        string operation,
        string command,
        Func<CommandScope, Task<JsonObject>> change,
        CancellationToken ct
    )
    {
        if (staff.OrgId != office.Id || staff.ActorId is not { } actor)
            throw Forbidden();
        var org = await FindAsync(slug, ct);
        if (org == Guid.Empty)
            throw new RuleException("NOT_FOUND", "Shop not found.");
        await commands.RunAsync(
            command,
            new CommandContext(org, staff.AppVersion),
            async scope =>
            {
                await scope.Db.ExecuteAsync($"SELECT pg_advisory_xact_lock(hashtextextended({office.Id.ToString()},0))", ct);
                if (!await Grants.HoldsAsync(scope.Db, office.Id, actor, permission, null, DateTimeOffset.UtcNow, ct))
                    throw Forbidden();
                var payload = await change(scope);
                payload["reviewerId"] = actor.ToString();
                await scope.AuditAsync(operation, new AuditDetails(payload), ct);
                scope.Context = staff;
                payload["tenant"] = org.ToString();
                return new Outcome<bool>(true, new AuditDetails(payload));
            },
            ct
        );
    }

    private static RuleException Forbidden() => new("FORBIDDEN", "This action is reserved for Shopper staff.");
}
