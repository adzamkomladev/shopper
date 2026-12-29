using Shopper.Desktop.Customers;
using Shopper.Desktop.Features.Customers;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Customers;

namespace Shopper.Desktop.Features.Selling;

/// <summary>Whose sale it is, and what the shop keeps for them.</summary>
public sealed partial class CounterPage
{
    /// <summary>What they may spend, or null while only the server knows.</summary>
    private AccountView? _account;
    private string? _accountProblem;

    private void Buyer()
    {
        if (_basket.Customer is not { } customer)
            return;
        using (
            Row(role: Role.Group, label: "Customer")
                .MinHeight(60)
                .PadX(24)
                .PadY(6)
                .Gap(8)
                .ItemsCenter()
                .Fill(Colors.Surface)
                .KeepSize()
        )
        {
            using (Column().Grow().MinWidth(0))
            {
                Text(customer.Name).Bold().Ellipsis();
                Text(customer.Mark is { } mark ? Format($"{mark}. {Standing()}") : Standing()).Small().Muted().Ellipsis();
            }
            Button("Account payment", AccountCommand).MinHeight(44).Tooltip("Alt+A").Focusable(false);
            if (cashier.May(Permissions.WriteCustomers))
                Button("Edit", CorrectCommand, ButtonKind.Ghost, label: $"Edit {customer.Name}")
                    .MinHeight(44)
                    .Tooltip("Alt+E")
                    .Focusable(false);
            Button(Icons.Close, DetachCommand, ButtonKind.Ghost, label: $"Take {customer.Name} off this sale")
                .Size(44)
                .Tooltip("Alt+R")
                .Focusable(false);
        }
        Divider();
    }

    private string Standing()
    {
        if (_account is not { } account)
            return _accountProblem ?? "Asking what they may spend…";
        string?[] parts =
        [
            account.Balance > 0 ? $"Owes {Money.ToDecimal(account.Balance)}" : null,
            account.Available > 0 ? $"may spend {Money.ToDecimal(account.Available)} on account" : null,
            account is { LoyaltyEnabled: true, Points: > 0 } ? $"{account.Points:N0} points" : null,
        ];
        var said = string.Join(", ", parts.Where(p => p is not null));
        return said.Length == 0 ? "No credit and no points" : char.ToUpperInvariant(said[0]) + said[1..];
    }

    /// <summary>Asks the server what they may spend. Without it the sale goes on, paid another way.</summary>
    private async void LearnAccount()
    {
        (_account, _accountProblem) = (null, null);
        KeepWay();
        if (_basket.Customer is not { } customer)
            return;
        AccountView? found = null;
        string? problem = null;
        try
        {
            found = await till.Counter.AccountAsync(cashier, customer.Id);
        }
        catch (RuleException refused)
        {
            problem =
                refused.Code == "OFFLINE" ? "Account and points need the shop’s server"
                // Added on this till a moment ago, and still on its way there.
                : customer.Pending ? "New customer"
                : refused.Message;
        }
        if (_basket.Customer?.Id == customer.Id)
            (_account, _accountProblem) = (found, problem);
        Invalidate();
    }

    [Command]
    private void Who() => FindBuyer(false);

    [Command]
    private void Invoice() => FindBuyer(true);

    private void FindBuyer(bool invoice)
    {
        if (_finished is not null || !cashier.May(Permissions.ReadCustomers))
            return;
        if (invoice && _basket.Customer is { } attached)
        {
            Choose(attached);
            return;
        }
        Ask(new CustomerFinder(till, cashier, Choose, typed => EditBuyer(null, typed), Answered, invoice), "who");

        void Choose(LocalCustomer customer)
        {
            if (invoice && customer.Fields.Tin is null)
                EditBuyer(customer, "");
            else
                Attach(customer);
        }

        void EditBuyer(LocalCustomer? customer, string typed)
        {
            if (!cashier.May(Permissions.WriteCustomers))
            {
                Answered();
                Problem = "Ask a manager to add the customer's TIN before creating their invoice.";
                return;
            }
            Fill(new CustomerForm(till, cashier, customer, typed, Attach, Answered, invoice));
        }
    }

    [Command]
    private void Correct()
    {
        if (_basket.Customer is { } customer && cashier.May(Permissions.WriteCustomers))
            Fill(new CustomerForm(till, cashier, customer, "", Attach, Answered));
    }

    private void Fill(CustomerForm form) => Ask(form, form.First);

    private async void Attach(LocalCustomer customer)
    {
        Answered();
        // A corrected customer is already on the sale; reading it again shows the new details.
        await ChangeAsync(() =>
            _basket.Customer?.Id == customer.Id ? till.Counter.ReadAsync(cashier) : till.Counter.AttachAsync(cashier, customer.Id)
        );
    }

    [Command]
    private async void Detach()
    {
        Focus("scan");
        if (_basket.Customer is not null)
            await ChangeAsync(() => till.Counter.AttachAsync(cashier, null));
    }

    [Command]
    private void Account()
    {
        if (_basket.Customer is { } customer)
            Ask(new AccountDialog(till, cashier, customer, _account?.Balance, PaidOn, Answered), "paid");
    }

    private void PaidOn(AccountSlip slip)
    {
        Answered();
        _ = till.Printing.AccountAsync(cashier, slip);
        say($"{Money.ToDecimal(slip.Amount)} onto the account of {slip.Customer}");
        // Shows straight away what it leaves them owing. The server says the same once the payment reaches it.
        if (_account is { } account)
        {
            var balance = account.Balance - slip.Amount;
            var available = Math.Max(0, account.Limit - balance - account.Held);
            _account = account with { Balance = balance, Available = available };
        }
    }
}
