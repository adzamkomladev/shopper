using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Selling;

/// <summary>One more, one fewer, or a typed amount.</summary>
public sealed partial class CounterPage
{
    private readonly TextEditor _quantity = new() { MaxLength = 8 };

    /// <summary>The line whose quantity is being typed.</summary>
    private Guid? _editing;

    [Command]
    private void Fewer(QuotedLine line) => ChangeBy(line, -Domain.Quantity.One);

    [Command]
    private void More(QuotedLine line) => ChangeBy(line, Domain.Quantity.One);

    private async void ChangeBy(QuotedLine line, long by) =>
        await ChangeAsync(() => till.Counter.SetQuantityAsync(cashier, line.Draft.Id, line.Draft.QuantityThousandths + by));

    [Command]
    private void Quantity()
    {
        if (Selected is { } line)
            Edit(line);
    }

    [Command]
    private void Edit(QuotedLine line)
    {
        _selected = _editing = line.Draft.Id;
        _quantity.SetText(Domain.Quantity.Format(line.Draft.QuantityThousandths));
        _quantity.SelectAll();
        Focus("quantity");
    }

    [Command]
    private async void SetQuantity()
    {
        if (_editing is not { } id)
            return;
        var typed = _quantity.Value;
        LeaveQuantity();
        if (Domain.Quantity.TryParse(typed, out var thousandths))
            await ChangeAsync(() => till.Counter.SetQuantityAsync(cashier, id, thousandths));
        else
            Problem = "Type a quantity, for example 3 or 0.75.";
    }

    [Command]
    private void LeaveQuantity()
    {
        _editing = null;
        Focus("scan");
    }
}
