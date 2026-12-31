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

/// <summary>Work a command leaves behind it, done after it commits.</summary>
public abstract record Job(Guid OrgId);

public sealed record ApprovalMoved(Guid OrgId, Guid Id, DateTimeOffset ExpiresAt, bool Decided) : Job(OrgId);

public sealed record FiscalQueued(Guid OrgId, Guid StoreId) : Job(OrgId);

public sealed record OrderMoved(Guid OrgId, Guid OrderId) : Job(OrgId);

public sealed record SettlementRequested(Guid OrgId, DateOnly Day, Guid RequestId) : Job(OrgId);

/// <summary>A store's data moved: every open screen of that store re-reads what it shows.</summary>
public sealed record StoreChanged(Guid OrgId, Guid StoreId, string Topic, long Head) : Job(OrgId);

/// <summary>A price was set for a later moment.</summary>
public sealed record PriceScheduled(Guid OrgId, Guid PriceId, DateTimeOffset StartsAt) : Job(OrgId);

/// <summary>A customer's account changed, so the date its interest or expiring points fall due may have moved.</summary>
public sealed record AccountDue(Guid OrgId, Guid CustomerId) : Job(OrgId);

public static class Topics
{
    public const string Catalogue = "catalogue";
    public const string Sales = "sales";
    public const string Registers = "registers";
    public const string Customers = "customers";
    public const string Payments = "payments";
}

/// <summary>Something happened to a mobile money payment that its workflow waits for.</summary>
public sealed record MomoMoved(Guid OrgId, string Reference, MomoMessage Message) : Job(OrgId);

/// <summary>A MoMo refund was asked for, or the provider settled it.</summary>
public sealed record MomoRefundMoved(Guid OrgId, Guid Id, bool Settled = false) : Job(OrgId);

/// <param name="Phone">Whom to ask. Travels only in the first message; the record keeps its last four digits.</param>
public sealed record MomoMessage(string Kind, string? Phone = null, string? Email = null, string? Code = null)
{
    public const string Charge = "charge";
    public const string SendCode = "code";
    public const string Settled = "settled";
}

/// <summary>Stages a job in the command's own transaction: it runs if, and only if, the change commits.</summary>
public interface IJobOutbox
{
    Task StageAsync(Job job, Npgsql.NpgsqlTransaction transaction, CancellationToken ct);
}

/// <summary>A store's trading day, or the organization's anchor for that date.</summary>
public sealed record DayScheduled(Guid OrgId, Guid? StoreId, DateOnly Day) : Job(OrgId);

public sealed record VerificationRequested(Guid OrgId, Guid RequestId) : Job(OrgId);

public sealed record OrderConfirmed(Guid OrgId, Guid OrderId) : Job(OrgId);

public sealed record OrderRefundDue(Guid OrgId, Guid Refund) : Job(OrgId);

public sealed record OrderCollection(Guid OrgId, Guid Order, Guid Payment, bool Verify) : Job(OrgId);

public sealed record ShopCodeRequested(Guid OrgId, Guid Login, int Send) : Job(OrgId);

public sealed record IdentityCodeRequested(Guid OrgId, Guid Case, int Send) : Job(OrgId);

public sealed record OrderTextDue(Guid OrgId, Guid OrderId, bool Review, string? Status = null) : Job(OrgId);
