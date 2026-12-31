using Shopper.Desktop.Customers;
using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Customers;

/// <summary>Takes money onto a customer's account: what they owe, or a deposit for later.</summary>
public sealed partial class AccountDialog(
    Till till,
    Cashier cashier,
    LocalCustomer customer,
    long? owes,
    Action<AccountSlip> taken,
    Action closed
) : TillPage
{
    private readonly TextEditor _amount = new() { MaxLength = 12 };
    private readonly TextEditor _reference = new() { MaxLength = 100 };
    private string _method = TenderKinds.Cash;

    /// <summary>What is wrong is about the amount, and not about the transaction it names.</summary>
    private bool _onAmount = true;

    /// <summary>Left empty, the box means what it shows: all they owe.</summary>
    private long? Typed =>
        _amount.Length == 0 && owes is > 0 ? Money.RoundCash(owes.Value, Money.Pesewa)
        : Money.TryParse(_amount.Value, out var amount) && amount > 0 && amount % Money.Pesewa == 0 ? amount
        : null;

    private bool Cash => _method == TenderKinds.Cash;

    protected override void Render()
    {
        Typing = _amount;
        using (Dialog().Width(420).Pad(24).Gap(14).OnDismiss(CloseCommand))
        {
            DialogTitle("Record an account payment");
            using (Column().Gap(2))
            {
                Text(customer.Mark is { } mark ? Format($"{customer.Name}, {mark}") : customer.Name).Bold().Ellipsis();
                Text(
                        owes switch
                        {
                            null => "Offline, so what they owe is not known.",
                            > 0 => $"Owes {Money.ToDecimal(owes.Value)}",
                            < 0 when Typed is { } paid =>
                                $"Deposit {Money.ToDecimal(-owes.Value)} · After this {Money.ToDecimal(Money.Add(-owes.Value, paid))}",
                            < 0 => $"Deposit {Money.ToDecimal(-owes.Value)}",
                            _ => "Owes nothing. This is kept as a deposit.",
                        }
                    )
                    .Wrap();
                Text("This goes onto their account. It does not pay for the sale on the till.").Muted().Wrap();
            }
            using (Segmented(label: "How they pay").FillWidth().Fill(Colors.Background).Border(1, Colors.Border))
            {
                Outlined(Segment("Cash", Cash, MethodCommand(TenderKinds.Cash)), Cash);
                Outlined(Segment("MoMo", !Cash, MethodCommand(TenderKinds.Momo)), !Cash);
            }
            using (Field("Amount, GH₵", _onAmount ? Problem : null, id: "paid"))
                Entry(_amount, "paid", owes is > 0 ? Look.Typed(owes.Value) : "0.00", 52).OnKey(Keys.Enter, TakeCommand);
            if (Cash)
                Keypad(decimals: true, height: 46);
            else
                using (
                    Field("Transaction ID", _onAmount ? null : Problem, "From the message on the shop’s phone", id: "reference")
                )
                    Entry(_reference, "reference").OnKey(Keys.Enter, TakeCommand);
            using (Row().Gap(8))
            {
                Button("Cancel", CloseCommand).MinHeight(52);
                Button(
                        Busy ? "Saving…"
                            : Typed is { } sum ? Format($"Record {Money.ToDecimal(sum)} on account")
                            : "Record on account",
                        TakeCommand,
                        ButtonKind.Primary
                    )
                    .Grow()
                    .MinHeight(52)
                    .Disabled(Busy);
            }
        }
    }

    [Command]
    private void Method(string kind)
    {
        (_method, Problem) = (kind, null);
        Focus("paid");
    }

    [Command]
    private async void Take()
    {
        _onAmount = Cash || Typed is null;
        if (Typed is not { } amount)
        {
            Problem = "Type the amount, for example 50 or 45.50.";
            Focus("paid");
            return;
        }
        // 34.608 is shown as 34.61. Paying what is shown clears the account, and leaves no part of a pesewa on it.
        amount = Settlement.Meant(amount, owes ?? 0);
        AccountSlip? slip = null;
        var reference = Cash ? null : _reference.Value;
        await OnceAsync(async () => slip = await till.Accounts.TakeAsync(cashier, customer.Id, _method, amount, reference));
        if (slip is null)
        {
            Focus(Cash ? "paid" : "reference");
            return;
        }
        till.Nudge();
        taken(slip);
    }

    [Command]
    private void Close() => closed();
}
