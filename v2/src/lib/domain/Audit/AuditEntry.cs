using System.Text.Json.Nodes;

namespace Shopper.Domain.Audit;

/// <summary>One link of an organization's audit chain, on the server or on a till.</summary>
public sealed record AuditEntry
{
    public static readonly string Genesis = new('0', 64);

    public required Guid Id { get; init; }
    public required Guid OrgId { get; init; }
    public Guid? ActorId { get; init; }
    public string? Role { get; init; }
    public Guid? DeviceId { get; init; }
    public Guid? BranchId { get; init; }
    public Guid? ApproverId { get; init; }
    public string? Reason { get; init; }
    public string? Entity { get; init; }
    public Guid? EntityId { get; init; }
    public JsonNode? Before { get; init; }
    public JsonNode? After { get; init; }
    public required string AppVersion { get; init; }
    public required string Command { get; init; }
    public required JsonNode Payload { get; init; }
    public required long ChainSeq { get; init; }
    public required string PrevHash { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? DeviceTime { get; init; }

    /// <summary>A fixed projection (format 1): a new column never invalidates an existing hash.</summary>
    public string Hash() => Hash(EntityId?.ToString());

    // V1 till audit entries may identify an entity by a non-UUID reference.
    public string Hash(string? entityId) =>
        CanonicalJson.Hash(
            new JsonObject
            {
                ["format"] = 1,
                ["id"] = Id.ToString(),
                ["orgId"] = OrgId.ToString(),
                ["actorId"] = ActorId?.ToString(),
                ["role"] = Role,
                ["deviceId"] = DeviceId?.ToString(),
                ["branchId"] = BranchId?.ToString(),
                ["approverId"] = ApproverId?.ToString(),
                ["reason"] = Reason,
                ["entity"] = Entity,
                ["entityId"] = entityId,
                ["before"] = Before?.DeepClone(),
                ["after"] = After?.DeepClone(),
                ["appVersion"] = AppVersion,
                ["command"] = Command,
                ["payload"] = Payload.DeepClone(),
                ["chainSeq"] = ChainSeq,
                ["prevHash"] = PrevHash,
                ["createdAt"] = IsoTime.Format(CreatedAt),
                ["deviceTime"] = DeviceTime is { } at ? IsoTime.Format(at) : null,
            }
        );
}
