using System.Text.Json.Nodes;

namespace Shopper.Persistence.Commands;

/// <summary>Who is acting, for which organization, from where. It comes from the verified session, never from the request body.</summary>
public sealed record CommandContext(Guid OrgId, string AppVersion)
{
    public Guid? ActorId { get; init; }
    public string? Role { get; init; }
    public Guid? DeviceId { get; init; }
    public Guid? BranchId { get; init; }
    public Guid? ApproverId { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset? DeviceTime { get; init; }
}

/// <summary>What a command writes to the audit log.</summary>
public sealed record AuditDetails(JsonObject Payload)
{
    public string? Entity { get; init; }
    public Guid? EntityId { get; init; }
    public JsonNode? Before { get; init; }
    public JsonNode? After { get; init; }
}

/// <summary>A command's answer. No audit details means a replay: nothing changed, so nothing is logged.</summary>
public sealed record Outcome<T>(T Output, AuditDetails? Audit);

/// <summary>A store's data moved: every open screen of that store re-reads what it shows.</summary>
public sealed record StoreChanged(Guid OrgId, Guid StoreId, string Topic, long Head);

public static class Topics
{
    public const string Catalogue = "catalogue";
    public const string Sales = "sales";
    public const string Registers = "registers";
}

/// <summary>Stages a job in the command's own transaction: it runs if, and only if, the change commits.</summary>
public interface IJobOutbox
{
    Task StageAsync(StoreChanged change, Npgsql.NpgsqlTransaction transaction, CancellationToken ct);
    Task StartPriceWindowAsync(
        Guid orgId,
        Guid priceId,
        DateTimeOffset startsAt,
        Npgsql.NpgsqlTransaction transaction,
        CancellationToken ct
    );
}
