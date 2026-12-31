using Shopper.Desktop.Customers;
using Shopper.Desktop.Selling;
using Shopper.Domain.Access;

namespace Shopper.Desktop.Features.Customers;

/// <summary>Finds a customer by phone or name, over the sale that is waiting for them.</summary>
public sealed partial class CustomerFinder(
    Till till,
    Cashier cashier,
    Action<LocalCustomer> chosen,
    Action<string> add,
    Action closed,
    bool invoice = false
) : TillPage
{
    private readonly TextEditor _who = new() { MaxLength = 80 };
    private IReadOnlyList<LocalCustomer> _found = [];
    private string _foundFor = "";

    /// <summary>The one Enter takes. Of several, none until someone points at one.</summary>
    private int _lit = -1;

    private bool MayAdd => cashier.May(Permissions.WriteCustomers);
    private bool Searched => _foundFor.Length > 0;

    protected override void Render()
    {
        using (Dialog().Width(520).Pad(24).Gap(16).OnDismiss(CloseCommand).DismissOnScrim())
        {
            DialogTitle(invoice ? "Create invoice" : "Who is buying?");
            TextField(_who, "024 111 2222 or Auntie Esi", id: "who", label: "Customer’s phone or name")
                .FillWidth()
                .MinHeight(52)
                .FontSize(18)
                .OnChange(SearchCommand)
                .OnKey(Keys.Enter, TakeCommand)
                .OnKey(Keys.Up, StepCommand(-1))
                .OnKey(Keys.Down, StepCommand(1));
            if (_found.Count > 0)
                using (ListBox(label: "Customers"))
                    foreach (var (row, customer) in _found.Index())
                        Found(customer, row == _lit);
            else
                Text(Searched ? Format($"Nobody matches “{_foundFor}”.") : "Type at least two characters.").Muted();
            using (Row().Gap(8))
            {
                Button("Cancel", CloseCommand).MinHeight(48);
                Spacer();
                if (MayAdd)
                    Button(
                            "Add a new customer",
                            AddCommand,
                            _found.Count == 0 && Searched ? ButtonKind.Primary : ButtonKind.Standard
                        )
                        .MinHeight(48);
            }
        }
    }

    private void Found(LocalCustomer customer, bool lit)
    {
        using (ListItem(lit, ChooseCommand(customer), id: customer.Id).MinHeight(52).PadX(12).Gap(12).ItemsCenter().Radius(6))
        {
            using (Column().Grow().MinWidth(0))
            {
                Text(customer.Name).Bold().Ellipsis();
                var person = customer.Fields.BusinessName is null ? null : customer.Fields.Name;
                if ((customer.Mark ?? person) is { } only)
                    Text(person is not null && customer.Mark is { } mark ? Format($"{person}, {mark}") : only)
                        .Small()
                        .Muted()
                        .Ellipsis();
            }
            Text(customer.Fields.Phone).Muted();
        }
    }

    [Command]
    private async void Search()
    {
        var typed = _who.Value.Trim();
        IReadOnlyList<LocalCustomer> found = [];
        await TryAsync(async () => found = await till.Customers.FindAsync(cashier, typed));
        // A slower answer to an older question must not replace this one.
        if (typed == _who.Value.Trim())
            (_found, _foundFor, _lit) = (found, typed.Length < 2 ? "" : typed, found.Count == 1 ? 0 : -1);
    }

    [Command]
    private void Step(int by)
    {
        if (_found.Count > 0)
            _lit = Math.Clamp(_lit + by, 0, _found.Count - 1);
    }

    [Command]
    private void Take()
    {
        if (_foundFor != _who.Value.Trim())
            return;
        if (_lit >= 0)
            chosen(_found[_lit]);
        else if (_found.Count > 0)
            _lit = 0;
        else if (MayAdd && Searched)
            add(_foundFor);
    }

    [Command]
    private void Choose(LocalCustomer customer) => chosen(customer);

    [Command]
    private void Add() => add(_who.Value.Trim());

    [Command]
    private void Close() => closed();
}
