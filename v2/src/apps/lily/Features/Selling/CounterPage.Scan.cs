using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Access;

namespace Shopper.Desktop.Features.Selling;

/// <summary>One box for a scanner, a typed code and a product's name.</summary>
public sealed partial class CounterPage
{
    private const int MostShown = 8;
    private readonly TextEditor _scan = new() { MaxLength = 80 };
    private IReadOnlyList<FoundProduct> _found = [];
    private string _foundFor = "";
    private int _lit;

    private bool Searching => _foundFor.Length > 0 && _scan.Length > 0;

    private void ScanBox()
    {
        var empty = _scan.Length == 0;
        using (Row().MinHeight(64).PadX(24).Gap(14).ItemsCenter().Fill(Colors.Surface).KeepSize().OnFocusChange(ListeningCommand))
        {
            Icon(Look.Scan, role: Role.Decoration).Size(22).TextColor(FocusIsIn("scan") ? Colors.AccentText : Colors.MutedText);
            _scan.Suggesting = Searching;
            using (
                Within(
                    TextField(_scan, "Scan, or type a product name", id: "scan", label: "Scan or search")
                        .Grow()
                        .MinHeight(48)
                        .FontSize(18)
                        .Border(FocusIsIn("scan") ? 2 : 1, FocusIsIn("scan") ? Colors.Accent : Colors.FieldBorder)
                        .OnChange(EditedCommand)
                        .OnKey(Keys.Enter, TakeCommand)
                        .OnKey(Keys.Escape, empty ? null : ForgetCommand)
                        .OnKey(Keys.Up, StepCommand(-1))
                        .OnKey(Keys.Down, StepCommand(1))
                        .OnKey(Keys.Delete, empty && Selected is { } line ? RemoveCommand(line) : null)
                )
            )
                if (Searching)
                    Results();
            if (_basket.Customer is null && cashier.May(Permissions.ReadCustomers))
            {
                Button("Add customer", WhoCommand).MinHeight(48).Tooltip("Alt+U").Focusable(false);
                Button("Invoice", InvoiceCommand).MinHeight(48).Tooltip("Alt+I").Focusable(false);
            }
        }
        Divider();
    }

    /// <summary>Draws the box again, so the cashier can see where the next scan will land.</summary>
    [Command]
    private void Listening() { }

    private void Results()
    {
        using (Popup(PopupPlacement.Below).Pad(6))
        {
            if (_found.Count == 0)
                Text($"Nothing is called “{_foundFor}”.").Muted().Pad(12);
            using (ListBox(label: "Products"))
                for (var row = 0; row < Math.Min(_found.Count, MostShown); row++)
                {
                    var product = _found[row];
                    using (
                        ListItem(row == _lit, AddCommand(product), id: product.Id)
                            .MinHeight(48)
                            .PadX(12)
                            .Gap(12)
                            .ItemsCenter()
                            .Radius(6)
                    )
                    {
                        Text(product.Name).Grow().Ellipsis();
                        Text(product.Price is { } price ? Money.ToDecimal(price) : "No price")
                            .Muted(product.Price is null)
                            .Bold(product.Price is not null);
                    }
                }
        }
    }

    [Command]
    private void Scan()
    {
        NextCustomer();
        Focus("scan");
    }

    [Command]
    private void Loose()
    {
        NextCustomer();
        _scan.Insert(_loose.Text);
        Focus("scan");
        Edited();
    }

    [Command]
    private async void Edited()
    {
        Problem = null;
        var typed = _scan.Value.Trim();
        // A scanner sends digits and presses Enter itself; a list flickering behind it helps nobody.
        if (typed.Length < 2 || typed.All(char.IsAsciiDigit))
        {
            _foundFor = "";
            return;
        }
        var found = await till.Counter.SearchAsync(typed);
        if (typed != _scan.Value.Trim())
            return;
        (_found, _foundFor, _lit) = (found, typed, 0);
    }

    [Command]
    private async void Take()
    {
        var typed = _scan.Value.Trim();
        if (typed.Length == 0)
            return;
        var lit = _foundFor == typed && _lit < _found.Count ? _found[_lit] : null;
        // Emptied before anything is awaited, so the next scan never lands behind this one.
        Forget();
        await ChangeAsync(async () =>
        {
            if (lit is null && !typed.All(char.IsAsciiDigit))
                lit = (await till.Counter.SearchAsync(typed)).FirstOrDefault();
            return lit is null ? await till.Counter.ScanAsync(cashier, typed) : await PickAsync(lit);
        });
    }

    [Command]
    private async void Add(FoundProduct product)
    {
        Forget();
        Focus("scan");
        await ChangeAsync(() => PickAsync(product));
    }

    private Task<BasketView> PickAsync(FoundProduct product) =>
        product.MatchedBarcode is { } code ? till.Counter.ScanAsync(cashier, code) : till.Counter.AddAsync(cashier, product.Id);

    [Command]
    private void Forget()
    {
        _scan.SetText("");
        _foundFor = "";
    }

    /// <summary>Up and Down move through what was found, or through the basket when nothing is being looked for.</summary>
    [Command]
    private void Step(int by)
    {
        if (Searching)
        {
            _lit = Math.Clamp(_lit + by, 0, Math.Max(0, Math.Min(_found.Count, MostShown) - 1));
            return;
        }
        var at = Lines.ToList().FindIndex(l => l.Draft.Id == _selected);
        if (Lines.Count > 0)
            Pick(Lines[Math.Clamp(at + by, 0, Lines.Count - 1)]);
    }
}
