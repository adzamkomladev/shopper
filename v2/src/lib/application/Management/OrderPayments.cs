using Shopper.Application.Orders;
using Shopper.Contracts;
using Shopper.Domain;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> OrderPaymentsAsync(CancellationToken ct)
    {
        var payments = await PaymentExceptions.ReadAsync(Db, Org, Branches, Offset / Size + 1, ct, Size, Target, Pattern);
        var rows = payments
            .Select(payment => new DeskRow(
                payment.Id.ToString(),
                payment.CanRecord
                    ? $"Order {payment.Order} · {payment.Reason?.Replace('_', ' ')} · {Money.Format(payment.Amount)} · Refund {payment.Id}"
                    : $"Order {payment.Order} · {(payment.Kind == "charge" ? "Check charge" : "Check refund")}",
                $"{payment.Branch} · {payment.Provider} · {payment.Status.Replace('_', ' ')} · {payment.At:dd MMM yyyy HH:mm}"
                    + $"\nPayment {payment.Reference}"
                    + (
                        payment.ProviderPayment is { } original && original != payment.Reference.ToString()
                            ? $"\nProvider payment {original}"
                            : ""
                    )
                    + (payment.Reason is { } reason ? $"\nRefund {payment.Id} · {reason.Replace('_', ' ')}" : "")
                    + (payment.RefundId is { } refund ? $"\nProvider refund {refund}" : ""),
                Money.Format(payment.Amount),
                $"{payment.Status}/{payment.Reference}/{payment.Amount}",
                payment.CanRecord
                    ? [new("record", "Record completed refund", [new("reference", "Hubtel refund reference")], true)]
                    : []
            ))
            .ToList();
        return new(
            "Check the original payment with the provider. Record a Hubtel refund only after the transfer succeeds. Recording it sends no money.",
            [],
            rows
        );
    }
}
