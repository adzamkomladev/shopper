using Shopper.Desktop.Returns;
using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;

namespace Shopper.Desktop.Features.Sales;

/// <summary>
/// What this till sold. A customer comes back with a receipt: find it here, or by its number when another till made it, see
/// the paper again and take the goods back.
/// </summary>
public sealed partial class SalesPage(Till till, Cashier cashier) : TillPage
{
    private readonly TextEditor _search = new() { MaxLength = 80 };
    private IReadOnlyList<PastSale>? _sales;
    private FoundSale? _found;

    /// <summary>The sale on the right, or the credit note just made for it.</summary>
    private ReceiptDocument? _shown;
    private ReturnPage? _returning;

    /// <summary>Counts what was asked for. An answer to anything but the last is not shown.</summary>
    private int _asked;

    public async void Refresh()
    {
        await ListAsync();
        await LookForPrinterAsync(till);
        Invalidate();
    }

    private async Task ListAsync() => _sales = await till.Returns.ListAsync(_search.Value);

    protected override void Render()
    {
        if (_returning is { } page)
        {
            Place(page);
            return;
        }
        Shortcut(Keys.F2, FindCommand);
        Shortcut(Keys.E, KeyModifiers.Alt, ReturnCommand);
        Shortcut(Keys.R, KeyModifiers.Alt, PrintCommand);
        using (Content("Sales").Direction(Axis.Row))
        {
            using (Column().Share())
            {
                using (Row().MinHeight(64).PadX(24).Gap(14).ItemsCenter().Fill(Colors.Surface).KeepSize())
                    SearchField(_search, "Receipt number or customer", id: "sales")
                        .Grow()
                        .MinHeight(48)
                        .FontSize(18)
                        .Border(FocusIsIn("sales") ? 2 : 1, FocusIsIn("sales") ? Colors.Accent : Colors.FieldBorder)
                        .OnFocusChange(FocusMovedCommand)
                        .OnChange(SearchCommand)
                        .OnKey(Keys.Enter, FirstCommand);
                Divider();
                if (Problem is not null)
                    using (Column().Pad(12).KeepSize())
                        ProblemBanner();
                List();
            }
            Box().Width(1).Fill(Colors.Border).KeepSize();
            using (Column(role: Role.Complementary, label: "The sale").Width(ByWidth(1200, 392, 440)).Fill(Colors.Surface))
                Chosen();
        }
    }

    private void List()
    {
        if (_sales is null)
            return;
        if (_sales.Count == 0)
        {
            using (Column().Grow().ItemsCenter().Justify(Justify.Center).Gap(8).Pad(24))
            {
                var looking = _search.Value.Trim().Length > 0;
                var elsewhere = _found is { Here: false };
                Text(
                        elsewhere ? "Sold on another till"
                        : looking ? "No sale on this till matches"
                        : "No sales on this till yet"
                    )
                    .Heading()
                    .Bold();
                if (looking && !elsewhere)
                    Text("For a sale made on another till, type the whole receipt number and press Enter.")
                        .Muted()
                        .Wrap()
                        .TextAlign(TextAlign.Center);
            }
            return;
        }
        using (ListBox(label: "Sales").Grow().MinHeight(0).ScrollY())
            foreach (var (row, sale) in _sales.Index())
            {
                Sale(sale);
                Divider(id: row);
            }
    }

    private void Sale(PastSale sale)
    {
        using (
            ListItem(sale.Id == _found?.Sold.Sale.Id, ShowCommand(sale), id: sale.Id)
                .MinHeight(64)
                .PadX(24)
                .PadY(8)
                .Gap(16)
                .ItemsCenter()
                .Radius(0)
                .BorderStart(4, Edge(sale.Id == _found?.Sold.Sale.Id))
                .KeepSize()
        )
        {
            using (Column().Grow().MinWidth(0).Gap(2))
            {
                Text(sale.Receipt ?? "No number yet").Bold().Ellipsis();
                Text($"{sale.At:d MMM, HH:mm}{(sale.Customer is null ? "" : ", ")}{sale.Customer}").Small().Muted().Ellipsis();
                if (sale.Problem is { } problem)
                    Text(problem).Small().TextColor(Colors.Error).Wrap();
            }
            if (sale.Returned)
                Badge("Has returns", NoticeKind.Neutral);
            Text(Money.ToDecimal(sale.Total)).FontSize(17).Bold().KeepSize();
        }
    }

    [Command]
    private void Find() => Focus("sales");

    [Command]
    private async void Search()
    {
        _asked++;
        await ListAsync();
        // What is on the right is acted on, so it never outlives its row.
        if (_sales?.Any(s => s.Id == _found?.Sold.Sale.Id) != true)
            (_found, _shown) = (null, null);
        Invalidate();
    }

    /// <summary>Enter opens what is listed first, or asks the shop's server for a number this till does not know.</summary>
    [Command]
    private async void First()
    {
        var typed = _search.Value;
        await ListAsync();
        if (_sales is [var first, ..])
            Show(first);
        else if (await TakeAsync(() => till.Returns.FindAsync(typed)))
            Focus("sales");
    }

    [Command]
    private async void Show(PastSale sale) => await TakeAsync(() => till.Returns.OpenAsync(sale.Id));

    private async Task<bool> TakeAsync(Func<Task<FoundSale>> open)
    {
        var asked = ++_asked;
        FoundSale? found = null;
        await TryAsync(async () => found = await open());
        if (asked != _asked || found is null)
            return false;
        (_found, _shown) = (found, found.Sold.Receipt);
        LookForPaper();
        Invalidate();
        return true;
    }

    [Command]
    private void Return()
    {
        if (_found is not { } found || _shown?.Kind == "refund" || !Returnable(found))
            return;
        _returning = new ReturnPage(till, cashier, found, Returned);
        _returning.Open();
    }

    private async void Returned(ReceiptDocument? note)
    {
        // Left with its answer still missing, it is there to be finished, not to be made again.
        if (note is null && _found is { } left)
            await TryAsync(async () => _found = await till.Returns.AgainAsync(left));
        _returning = null;
        _shown = note ?? _shown;
        if (note is not null)
            _ = till.Printing.AfterAsync(cashier, note);
        Refresh();
        Focus("sales");
    }
}
