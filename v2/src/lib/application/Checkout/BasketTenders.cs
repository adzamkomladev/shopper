using Shopper.Application.Access;
using Shopper.Application.Customers;
using Shopper.Application.Payments;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

/// <summary>What the browser asks to pay with. Change and rounding are worked out here.</summary>
/// <param name="Reference">A MoMo payment that already came in and is on no sale.</param>
public sealed record Payment(
    string Kind,
    long Amount,
    string? ApprovalCode = null,
    string? Last4 = null,
    string? Phone = null,
    string? Network = null,
    int? Points = null,
    string? Reference = null
);

/// <summary>Turns what the cashier typed into payments on the basket, setting credit or points aside as it goes.</summary>
internal sealed class BasketTenders(CommandScope scope, Cashier cashier, OpenBasket open, MomoPayments momo)
{
    public List<SaleTender> Tenders { get; } = open.Tenders;

    /// <summary>A payer still has to approve on their phone.</summary>
    public bool Waiting { get; private set; } = open.Waiting;

    public async Task AddAsync(Payment payment, CancellationToken ct)
    {
        var settled = Settlement.Of(open.Quote.Totals.Gross, Tenders, open.Rounding, payment.Kind == TenderKinds.Cash);
        if (Tenders.Count > 0 && settled.Balance == 0)
            throw new RuleException("TENDER_OVERPAID", "Nothing is left to pay.");
        var amount = Settlement.Meant(payment.Amount, settled.Balance);
        // Points and a MoMo payment that already came in bring their own amount.
        var typed = payment.Kind != TenderKinds.Loyalty && payment.Reference is null;
        if (typed && amount <= 0 && settled.Total != 0)
            throw new RuleException("TENDER_INVALID", "Enter an amount above zero.");
        if (payment.Kind != TenderKinds.Cash && amount > settled.Balance)
            throw new RuleException("TENDER_OVERPAID", $"Only {Money.Format(settled.Balance)} is left to pay.");
        Tenders.Add(
            payment.Kind switch
            {
                TenderKinds.Cash or TenderKinds.Card => new SaleTender(
                    Guid.CreateVersion7(),
                    payment.Kind,
                    amount,
                    null,
                    payment.ApprovalCode,
                    payment.Last4
                ),
                TenderKinds.Momo => await MomoAsync(payment, amount, settled.Balance, ct),
                TenderKinds.Credit => await CreditAsync(amount, ct),
                TenderKinds.Loyalty => await PointsAsync(payment.Points ?? 0, settled.Balance, ct),
                _ => throw new RuleException("TENDER_INVALID", "Choose how the customer is paying."),
            }
        );
    }

    private async Task<SaleTender> MomoAsync(Payment payment, long amount, long left, CancellationToken ct)
    {
        await CashierSessions.RequireAsync(
            scope,
            cashier.Register,
            (cashier.OrgId, cashier.SessionId),
            cashier.Proof,
            Permissions.TakeMomo,
            null,
            ct
        );
        // The sign-in keeps the permissions it began with; charging a wallet needs the one held now.
        if (
            !await Grants.HoldsAsync(
                scope.Db,
                scope.OrgId,
                cashier.UserId,
                Permissions.TakeMomo,
                cashier.Register.BranchId,
                DateTimeOffset.UtcNow,
                ct
            )
        )
            throw new RuleException("FORBIDDEN", "Your role does not allow this. Ask a manager.");
        if (payment.Reference is { } earlier)
        {
            if (Tenders.Any(t => t.Reference == earlier))
                throw new RuleException("CONFLICT", "That MoMo payment is already on this basket.");
            var unused = (await MomoPayments.UnusedAsync(scope.Db, scope.Context, ct)).Find(p => p.Reference == earlier)
                ?? throw new RuleException("NOT_FOUND", "That MoMo payment is not free to use.");
            var paid = Settlement.Meant(unused.Amount, left);
            if (paid > left)
                throw new RuleException("TENDER_OVERPAID", $"Only {Money.Format(left)} is left to pay.");
            Waiting |= !MomoStatus.Settled(unused.Status);
            return new SaleTender(Guid.CreateVersion7(), TenderKinds.Momo, paid, earlier, Network: unused.Network);
        }
        var request = new MomoRequest(payment.Amount, payment.Phone ?? "", payment.Network ?? "");
        var (view, audit) = await momo.StartAsync(scope, request, ct);
        await scope.AuditAsync(MomoPayments.Started, audit!, ct);
        Waiting = true;
        return new SaleTender(Guid.CreateVersion7(), TenderKinds.Momo, amount, view.Reference, Network: view.Network);
    }

    private async Task<SaleTender> CreditAsync(long amount, CancellationToken ct)
    {
        var hold = await HoldAsync(TenderKinds.Credit, amount, null, ct);
        return new SaleTender(hold.Id, TenderKinds.Credit, amount);
    }

    private async Task<SaleTender> PointsAsync(int points, long left, CancellationToken ct)
    {
        var hold = await HoldAsync(TenderKinds.Loyalty, null, points, ct);
        var worth = hold.Worth;
        return worth > left
            ? throw new RuleException("TENDER_OVERPAID", $"Only {Money.Format(left)} is left to pay.")
            : new SaleTender(hold.Id, TenderKinds.Loyalty, worth, Points: points);
    }

    /// <summary>Set aside in the same transaction as the basket, so the two never disagree.</summary>
    private Task<Hold> HoldAsync(string kind, long? amount, int? points, CancellationToken ct)
    {
        if (open.Customer is not { } customer)
            throw new RuleException("CUSTOMER_UNKNOWN", "Add the customer to the sale first.");
        if (Tenders.Any(t => t.Kind == kind))
            throw new RuleException("CONFLICT", "The basket already has a payment of that kind. Take it off to change it.");
        return AccountHolds.TakeAsync(scope, Guid.CreateVersion7(), customer.Id, kind, amount, points, ct);
    }
}
