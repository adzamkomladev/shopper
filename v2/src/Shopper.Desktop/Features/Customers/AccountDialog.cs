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

    private bool Cash => _method == TenderKinds.Cash;

    protected override void Render()
    {
        Typing = _amount;
        using (Dialog().Width(420).Pad(24).Gap(14).OnDismiss(CloseCommand))
        {
            DialogTitle("Payment onto an account");
            using (Column().Gap(2))
            {
                Text(customer.Name).Bold().Ellipsis();
                Text(
                        owes switch
                        {
                            null => "What they owe is not known right now.",
                            > 0 => $"Owes {Money.ToDecimal(owes.Value)}",
                            < 0 => $"Has {Money.ToDecimal(-owes.Value)} in hand",
                            _ => "Owes nothing. This would be kept for them.",
                        }
                    )
                    .Small()
                    .Muted()
                    .Wrap();
            }
            using (Segmented(label: "How they pay").FillWidth().Fill(Colors.Background).Border(1, Colors.Border))
            {
                Segment("Cash", Cash, MethodCommand(TenderKinds.Cash)).Share().MinHeight(44).Center();
                Segment("MoMo", !Cash, MethodCommand(TenderKinds.Momo)).Share().MinHeight(44).Center();
            }
            using (Field("Amount, GH₵", Cash ? Problem : null, id: "paid"))
                Entry(_amount, "paid", owes is > 0 ? Look.Typed(owes.Value) : "0.00", 52).OnKey(Keys.Enter, TakeCommand);
            if (Cash)
                Keypad(decimals: true, height: 46);
            else
                using (Field("Transaction ID", Problem, "From the message on the shop’s phone", id: "reference"))
                    Entry(_reference, "reference").OnKey(Keys.Enter, TakeCommand);
            using (Row().Gap(8))
            {
                Button("Cancel", CloseCommand).MinHeight(52);
                Button(Busy ? "Saving…" : "Take the payment", TakeCommand, ButtonKind.Primary)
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
        // Left empty, the box means what it shows: all they owe.
        var typed = _amount.Length == 0 && owes is > 0 ? Look.Typed(owes.Value) : _amount.Value;
        if (!Money.TryParse(typed, out var amount) || amount <= 0)
        {
            Problem = "Type the amount, for example 50 or 45.50.";
            Focus("paid");
            return;
        }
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
