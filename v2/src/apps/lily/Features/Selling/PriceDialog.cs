using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Selling;

public sealed partial class PriceDialog(
    Till till,
    Cashier cashier,
    BasketView shown,
    SaleLine line,
    bool discount,
    List<Manager>? managers,
    Action<BasketView?> finish
) : TillPage
{
    private readonly TextEditor _amount = new() { MaxLength = 16 };
    private readonly TextEditor _reason = new() { MaxLength = 500 };
    private readonly TextEditor _pin = new() { MaxLength = 12, Filter = TextFilter.Number };
    private readonly string? _hint =
        discount ? "Taken off this line once. Enter 0 to remove it."
        : line.Override is { } changed ? $"The list price is {Money.ToDecimal(changed.ListPrice)}. Enter it to undo the change."
        : null;
    private Guid? _manager;

    protected override void Render()
    {
        using (Dialog().Width(460).Pad(24).Gap(12).OnDismiss(CancelCommand))
        {
            DialogTitle(discount ? "Line discount" : "Override unit price");
            Text(line.Name).Bold().Ellipsis();
            Text($"Current price {Money.ToDecimal(line.Tax.UnitPrice)} {Look.Each(line.BaseUnit)}").Muted();
            using (Field(discount ? "Discount, GH₵" : "New unit price, GH₵", null, _hint, id: "price-amount"))
                Entry(_amount, "price-amount", "0.00").OnKey(Keys.Enter, NextCommand);
            if (!discount)
                using (Field("Reason", null, id: "reason"))
                    Entry(_reason, "reason").OnKey(Keys.Enter, ApplyCommand);
            if (managers is not null)
            {
                if (managers.Count == 0)
                    Text("No manager is available. Connect to refresh this till’s approvals.").Wrap();
                using (RadioGroup(label: "Manager").MaxHeight(132).ScrollY())
                    foreach (var manager in managers)
                        Radio(manager.Name, manager.Id == _manager, ChooseCommand(manager), id: manager.Id)
                            .MinHeight(44)
                            .ItemsCenter();
                using (Field("Manager’s PIN", null, id: "pin"))
                    PasswordField(_pin, "").FillWidth().MinHeight(48).OnKey(Keys.Enter, ApplyCommand);
            }
            ProblemBanner();
            using (Row().Gap(8))
            {
                Button("Cancel", CancelCommand).MinHeight(48).Disabled(Busy);
                Spacer();
                Button(discount ? "Apply discount" : "Apply price", ApplyCommand, ButtonKind.Primary)
                    .MinHeight(48)
                    .Disabled(Busy);
            }
        }
    }

    [Command]
    private void Choose(Manager manager)
    {
        _manager = manager.Id;
        _pin.SetText("");
        Focus("pin");
    }

    [Command]
    private void Next()
    {
        if (discount)
            Apply();
        else
            Focus("reason");
    }

    [Command]
    private async void Apply()
    {
        if (!Money.TryParse(_amount.Value, out var amount))
        {
            Problem = "Enter an amount like 12.50.";
            Focus("price-amount");
            return;
        }
        if (managers is not null && (_manager is null || _pin.Length == 0))
        {
            Problem = "Choose a manager and enter their PIN.";
            return;
        }
        var change = new LineAdjustment(line.Id, amount, discount ? null : _reason.Value);
        BasketView? updated = null;
        await OnceAsync(async () => updated = await till.Counter.AdjustAsync(cashier, shown, change, _manager, _pin.Value));
        _pin.SetText("");
        if (updated is not null)
            finish(updated);
    }

    [Command]
    private void Cancel()
    {
        if (!Busy)
            finish(null);
    }
}
