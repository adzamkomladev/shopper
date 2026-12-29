using System.Text.Json.Serialization;

namespace Shopper.Contracts;

/// <summary>The portion of a cached sign-in the till may carry forward from its last server session.</summary>
public sealed record OfflineSession(Guid ParentSessionId, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, string[] Permissions)
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(7);
    public static readonly TimeSpan Length = TimeSpan.FromHours(8);

    public static bool Allowed(string permission) =>
        permission
            is not (
                Domain.Access.Permissions.ApproveRefund
                or Domain.Access.Permissions.ShopSettings
                or Domain.Access.Permissions.Discount
                or Domain.Access.Permissions.OverridePrice
                or "sale.void"
                or "shift.approve"
            );
}

public abstract record RegisterUpload(string Proof)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OfflineSession? Offline { get; init; }

    /// <summary>The server sign-in as the box signed it, for a box restored from a backup older than that sign-in.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Grant { get; init; }
}

/// <summary>What the till knows of the session behind a proof. Sent alone ahead of a live request.</summary>
public sealed record SessionUpload(string Proof) : RegisterUpload(Proof);

public sealed record SessionReply(bool Adopted);
