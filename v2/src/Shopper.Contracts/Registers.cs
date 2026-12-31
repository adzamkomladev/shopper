using System.Text.Json.Serialization;
using Shopper.Domain.Sales;

namespace Shopper.Contracts;

// The register API v1 tills already speak. Names and casing are the contract.

public sealed record EnrollRequest(Guid OrgId, string Code, string Name);

public sealed record RelocateRequest(Guid OrgId, Guid DeviceId, string Code);

public sealed record ReceiptCodes(string BranchCode, string DeviceCode);

public sealed record EnrollResponse(
    Guid DeviceId,
    Guid BranchId,
    Guid StoreId,
    string BranchName,
    string DeviceToken,
    ReceiptCodes ReceiptCodes
);

public sealed record LoginRequest(
    Guid DeviceId,
    string DeviceToken,
    Guid? UserId = null,
    string? Pin = null,
    string? Email = null,
    string? Password = null
);

public sealed record LoginResponse(
    Guid Id,
    string Token,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<string> Permissions,
    string RoleName,
    Guid UserId,
    string UserName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Grant = null
);

/// <summary>Who can sign in on this register with a PIN.</summary>
public sealed record StaffMember(Guid UserId, string Name, string RoleName, string Email);

public sealed record StaffResponse(string ShopName, string BranchName, string RegisterName, IReadOnlyList<StaffMember> Staff);

/// <summary>Which shop a server serves, for a till being set up.</summary>
public sealed record ShopResponse(Guid OrgId, string Name, string AppVersion, int Protocol);

/// <param name="Available">What could still be spent, when a customer's credit or points fell short.</param>
public sealed record ErrorResponse(
    string Error,
    string? Code = null,
    DateTimeOffset? LockedUntil = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Available = null
);

public sealed record HandshakeRequest(Guid RequestId, string AppVersion, int Protocol, int ReceiptLastUsed = 0);

public sealed record ReceiptAllocation(string BranchCode, string DeviceCode, IReadOnlyList<ReceiptBlock> Blocks);

public sealed record HandshakeResponse(
    Guid RequestId,
    string AppVersion,
    int Protocol,
    DateTimeOffset ServerTime,
    ReceiptAllocation Receipts,
    long Held,
    long? HeldStock = null,
    long? HeldRefunds = null,
    long? HeldPayments = null,
    long? HeldCustomers = null,
    long? HeldShifts = null
);

public static class Protocol
{
    /// <summary>v1's sync protocol: a v1 till and a v2 till talk to the same server.</summary>
    public const int Version = 5;

    public const string Header = "X-Shopper-Protocol";
    public const string DeviceHeader = "X-Shopper-Device";
    public const string SessionHeader = "X-Shopper-Session";
}
