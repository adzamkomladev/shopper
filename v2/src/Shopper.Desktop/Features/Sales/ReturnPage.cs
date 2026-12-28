using Shopper.Desktop.Registers;
using Shopper.Desktop.Returns;
using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Sales;

/// <summary>Takes goods back: what is coming back on the left, what the customer gets for it on the right.</summary>
public sealed partial class ReturnPage(Till till, Cashier cashier, FoundSale found, Action<ReceiptDocument?> done) : TillPage
{
    /// <summary>Made once, so pressing twice refunds once.</summary>
    private readonly Guid _id = Guid.CreateVersion7();
    private readonly Dictionary<Guid, long> _taking = [];
    private readonly TextEditor _quantity = new() { MaxLength = 8 };
    private Guid? _editing;
    private RefundSnapshot? _preview;
    private string? _previewProblem;
    private IReadOnlyList<Manager> _managers = [];

    private SoldSale Sold => found.Sold;

    private List<ReturnedLine> Taking => [.. _taking.Where(t => t.Value > 0).Select(t => new ReturnedLine(t.Key, t.Value))];

    /// <summary>One thing sold is one thing coming back: chosen already.</summary>
    public async void Open()
    {
        Focus(found.Unanswered is null ? "reason" : "again");
        if (Sold.Sale.Lines.Where(Sold.Returnable).ToList() is [var only])
            _taking[only.Id] = Sold.Left(only);
        await AskManagersAsync();
        await PreviewAsync();
        Invalidate();
    }

    private async Task AskManagersAsync()
    {
        if (!found.NeedsManager)
            return;
        _managers = await till.Approvals.ManagersAsync(Permissions.ApproveRefund);
        _manager ??= _managers.Count > 0 ? _managers[0].Id : null;
    }

    protected override void Render()
    {
        Shortcut(Keys.F5, found.Unanswered is null ? RefundCommand : AgainCommand);
        using (Content("Return goods").OnKey(Keys.Escape, LeaveCommand).Direction(Axis.Row))
        {
            using (Column().Share())
            {
                using (Row().MinHeight(64).PadX(24).Gap(14).ItemsCenter().Fill(Colors.Surface).KeepSize())
                {
                    Button(Icons.Back, "Sales", LeaveCommand, ButtonKind.Ghost).MinHeight(44).Tooltip("Esc");
                    Text($"Return {Sold.Sale.ReceiptNumber}").FontSize(17).Bold().Grow().Ellipsis();
                    if (found.Unanswered is null)
                        Button(Whole ? "Clear selection" : "Select all items", AllCommand).MinHeight(44);
                }
                Divider();
                using (Column(role: Role.List, label: "Goods sold").Grow().MinHeight(0).ScrollY())
                    foreach (var (row, line) in Sold.Sale.Lines.Index())
                    {
                        Line(line);
                        Divider(id: row);
                    }
            }
            Box().Width(1).Fill(Colors.Border).KeepSize();
            using (
                Column(id: "refund", role: Role.Complementary, label: "Refund")
                    .Width(ByWidth(1200, 360, 400))
                    .Fill(Colors.Surface)
            )
                if (found.Unanswered is { } waiting)
                    Unanswered(waiting);
                else
                    Refunding();
        }
    }

    private bool Whole => Sold.Sale.Lines.Where(Sold.Returnable).All(l => _taking.GetValueOrDefault(l.Id) == Sold.Left(l));

    private void Line(SaleLine line)
    {
        var (left, taking) = (Sold.Left(line), _taking.GetValueOrDefault(line.Id));
        using (Row(id: line.Id, role: Role.ListItem).MinHeight(72).PadX(24).PadY(8).Gap(16).ItemsCenter().KeepSize())
        {
            using (Column().Grow().MinWidth(0).Gap(2))
            {
                Text(line.Name).FontSize(17).Bold().Ellipsis();
                Text(
                        $"Sold {Amount(line.Tax.QuantityThousandths, line.BaseUnit)} for {Money.ToDecimal(line.Tax.Gross)}{Left(line, left)}"
                    )
                    .Small()
                    .Muted()
                    .Wrap();
            }
            if (found.Unanswered is null && Sold.Returnable(line))
                Stepper(line, left, taking);
        }
    }

    private static string Amount(long thousandths, string unit) =>
        Quantity.Format(thousandths) + (unit == "each" ? "" : $" {unit}");

    private string Left(SaleLine line, long left) =>
        Sold.FinalSale.GetValueOrDefault(line.ProductId) ? ", final sale"
        : left == 0 ? ", all returned"
        : left < line.Tax.QuantityThousandths ? $", {Amount(left, line.BaseUnit)} not yet returned"
        : "";

    private void Stepper(SaleLine line, long left, long taking)
    {
        using (Row(role: Role.Group, label: $"{line.Name} coming back").Gap(4).ItemsCenter().KeepSize())
        {
            if (_editing == line.Id)
            {
                TextField(_quantity, id: "taking", label: "How much is coming back")
                    .Width(104)
                    .MinHeight(44)
                    .FontSize(18)
                    .Border(2, Colors.Accent)
                    .OnKey(Keys.Enter, TypedCommand)
                    .OnKey(Keys.Escape, StopTypingCommand);
                return;
            }
            var step = line.BaseUnit == "each" ? Quantity.One : left;
            Button(Icons.Minus, TakeCommand(line, taking - step), ButtonKind.Ghost, label: "Less").Size(44).Disabled(taking == 0);
            Button(Quantity.Format(taking), TypeCommand(line)).MinWidth(64).MinHeight(44).FontSize(18);
            Button(Icons.Plus, TakeCommand(line, taking + step), ButtonKind.Ghost, label: "More")
                .Size(44)
                .Disabled(taking >= left);
        }
    }

    [Command]
    private async void Take(SaleLine line, long thousandths)
    {
        _taking[line.Id] = Math.Clamp(thousandths, 0, Sold.Left(line));
        await PreviewAsync();
    }

    [Command]
    private async void All()
    {
        var none = Whole;
        foreach (var line in Sold.Sale.Lines.Where(Sold.Returnable))
            _taking[line.Id] = none ? 0 : Sold.Left(line);
        await PreviewAsync();
    }

    [Command]
    private void Type(SaleLine line)
    {
        _editing = line.Id;
        _quantity.SetText(Quantity.Format(_taking.GetValueOrDefault(line.Id)));
        _quantity.SelectAll();
        Focus("taking");
    }

    /// <summary>Never more than there is to give back: the box then shows the most.</summary>
    [Command]
    private void Typed()
    {
        var line = Sold.Sale.Lines.First(l => l.Id == _editing);
        _editing = null;
        if (Quantity.TryParse(_quantity.Value, out var thousandths))
            Take(line, thousandths);
        Focus("reason");
    }

    [Command]
    private void StopTyping()
    {
        _editing = null;
        Focus("reason");
    }

    [Command]
    private void Leave() => done(null);

    private async Task PreviewAsync()
    {
        (_preview, _previewProblem) = (null, null);
        if (Taking is { Count: > 0 } taking)
            try
            {
                _preview = await till.Returns.PreviewAsync(cashier, found, taking, _method);
            }
            catch (RuleException refused)
            {
                _previewProblem = refused.Message;
            }
        Invalidate();
    }
}
