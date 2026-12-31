namespace Shopper.Application.Payments;

public sealed record MomoCharge(
    string Reference,
    long Amount,
    string Phone,
    string Network,
    string Email,
    string? Subaccount = null
);

/// <param name="Status">One of pending, otp, confirmed or failed.</param>
public sealed record MomoOutcome(string Status, string? ProviderReference = null, string? Message = null);

/// <param name="Status">One of pending, processed or failed.</param>
public sealed record MomoRefundOutcome(string Status, string ProviderReference);

public sealed record PayoutLine(string Reference, long Amount, long Fee);

public sealed record Payout(string Id, DateOnly SettledOn, List<PayoutLine> Lines);

/// <summary>Who collects a shop's mobile money.</summary>
public interface IMomoCollection
{
    /// <summary>Never throws for an answer that got lost: the charge may have gone through, so it is pending until verified.</summary>
    Task<MomoOutcome> ChargeAsync(MomoCharge charge, CancellationToken ct);

    /// <summary>Confirmed only when the provider names this payment and this amount.</summary>
    Task<MomoOutcome> VerifyAsync(string reference, long amount, CancellationToken ct);
}

public interface IMomoProvider : IMomoCollection
{
    /// <summary>False until the shop's key is set: MoMo is then not offered at all.</summary>
    bool Ready { get; }

    Task<List<Payout>> SettlementsAsync(DateOnly day, CancellationToken ct);

    Task<MomoOutcome> SubmitCodeAsync(string reference, long amount, string code, CancellationToken ct);

    Task<MomoRefundOutcome> RefundAsync(string reference, long amount, CancellationToken ct);

    Task<MomoRefundOutcome> VerifyRefundAsync(string providerReference, CancellationToken ct);
}
