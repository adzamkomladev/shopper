using System.Text.Json.Serialization;
using Shopper.Domain.Customers;

namespace Shopper.Contracts;

// The customer routes v1 tills already speak. Names and casing are the contract.

public sealed record CustomerUpload(Guid RequestId, string Proof, CustomerEvent Customer) : RegisterUpload(Proof);

/// <summary>A customer a till added or edited, perhaps while it was offline.</summary>
public sealed record CustomerEvent(int V, string Type, CustomerChange Customer)
{
    public const int Version = 1;
    public const string Created = "customer.created";
    public const string Updated = "customer.updated";
}

public sealed record CustomerChange(
    Guid OrgId,
    Guid SessionId,
    DateTimeOffset OccurredAt,
    Guid Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Phone = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BusinessName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Tin = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? BaseVersion = null,
    // Only the fields that changed. A field present and null was cleared.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, string?>? Changes = null
);

public sealed record AcceptedCustomer(Guid Id, int Version, Customer Customer);

/// <summary>Why the server will never take an upload. The till shows it and stops sending.</summary>
public sealed record Rejection(string Code, string Message);

public sealed record CustomerReply(
    Guid RequestId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AcceptedCustomer? Accepted = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Rejection? Rejected = null
);

/// <summary>The shop and cashier session a request on a customer's account is made under.</summary>
public sealed record AccountSession(Guid OrgId, Guid SessionId);

public sealed record AccountRequest(string Proof, AccountSession Session, Guid? RequestId = null) : RegisterUpload(Proof);

public sealed record HoldRequest(Guid RequestId, string Proof, HoldBody Hold) : RegisterUpload(Proof);

public sealed record HoldBody(
    Guid Id,
    Guid OrgId,
    Guid SessionId,
    Guid CustomerId,
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Amount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Points = null
);

public sealed record ReleaseRequest(Guid RequestId, string Proof, AccountSession Release) : RegisterUpload(Proof);

public sealed record HoldView(
    Guid Id,
    Guid CustomerId,
    string Kind,
    long? Amount,
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Points = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Value = null
);

public sealed record HoldReply(
    Guid RequestId,
    HoldView Hold,
    [property: JsonIgnore] bool Replayed = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ConfirmedAt = null
);

public sealed record AccountPaymentUpload(Guid RequestId, string Proof, AccountPaymentEvent Payment) : RegisterUpload(Proof);

public sealed record AccountPaymentEvent(int V, string Type, AccountPayment Payment)
{
    public const int Version = 1;
    public const string Recorded = "account.payment";
}

/// <summary>Money a customer paid onto their account at a drawer.</summary>
public sealed record AccountPayment(
    Guid OrgId,
    Guid SessionId,
    DateTimeOffset OccurredAt,
    Guid Id,
    Guid CustomerId,
    Guid ShiftId,
    string Method,
    long Amount,
    string? Reference
);

public sealed record AcceptedAccountPayment(Guid Id, Guid CustomerId, bool Replayed);

public sealed record AccountPaymentReply(
    Guid RequestId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AcceptedAccountPayment? Accepted = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Rejection? Rejected = null
);
