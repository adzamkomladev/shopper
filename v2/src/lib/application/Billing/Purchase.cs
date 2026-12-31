namespace Shopper.Application.Billing;

public sealed record BoxOptions(int ExtraTerminals = 0, int Years = 1);

public sealed record Purchase(
    Guid Id,
    long Amount,
    long Vat,
    int Terminals,
    int Months,
    bool Paid,
    string? Checkout,
    bool Issued
);
