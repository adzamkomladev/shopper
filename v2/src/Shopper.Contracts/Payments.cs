namespace Shopper.Contracts;

/// <param name="Reference">Chosen by the register, so asking twice charges once.</param>
public sealed record MomoRequest(long Amount, string Phone, string Network, Guid? Reference = null);

public sealed record MomoCode(string Otp);

/// <summary>A mobile money payment as a register sees it. The phone shows only its last four digits.</summary>
public sealed record MomoView(
    string Reference,
    long Amount,
    string Phone,
    string Network,
    string Status,
    string? FailureReason,
    DateTimeOffset? UpdatedAt = null
);

public sealed record MomoList(IReadOnlyList<MomoView> Payments);

public static class MomoStatus
{
    public const string Pending = "pending";

    /// <summary>The payer was sent a code, which the cashier types in.</summary>
    public const string Code = "otp";
    public const string Confirmed = "confirmed";
    public const string Failed = "failed";
    public const string Expired = "expired";

    public static bool Settled(string status) => status is Confirmed or Failed or Expired;
}
