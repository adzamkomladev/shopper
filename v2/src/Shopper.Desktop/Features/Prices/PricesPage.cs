using Shopper.Contracts;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Sync;
using Shopper.Domain;
using Shopper.Domain.Access;

namespace Shopper.Desktop.Features.Prices;

/// <summary>
/// Look up a price, and change it if your role allows. A price belongs to the whole shop or to this branch, so the change
/// needs the server; every till it touches hears of it at once, this one included.
/// </summary>
public sealed partial class PricesPage(Till till, Cashier cashier, Action<string> saved) : TillPage
{
    private readonly TextEditor _search = new() { MaxLength = 80 };
    private readonly TextEditor _price = new() { MaxLength = 12 };
    private readonly TextEditor _reason = new() { MaxLength = PriceRules.LongestReason };
    private IReadOnlyList<FoundProduct>? _found;

    /// <summary>What was typed when <see cref="_found"/> was read: the list is shown, and chosen from, only while it still matches.</summary>
    private string? _listFor;

    /// <summary>Counts the searches asked for.</summary>
    private int _asked;
    private FoundProduct? _chosen;

    /// <summary>The chosen product as this till last heard of it.</summary>
    private FoundProduct? _latest;

    /// <summary>The server said the price had moved on.</summary>
    private bool _refused;

    /// <summary>The last change was saved, so the panel follows the price until something is typed again.</summary>
    private bool _settled;
    private string? _priceProblem;
    private string? _reasonProblem;

    private bool Online => till.Status.Server == ServerState.Online;

    public async void Refresh()
    {
        await ReadAsync();
        Invalidate();
    }

    /// <summary>
    /// Reads the list, and the open product as it is now. A price being changed stays as it was opened: the server is told
    /// which price the person was looking at, so two people cannot change it over each other.
    /// </summary>
    private async Task ReadAsync()
    {
        var (open, typed, asked) = (_chosen, _search.Value, ++_asked);
        var worked = await TryAsync(async () =>
        {
            var list = await till.Counter.SearchAsync(typed);
            var now = open is null
                ? null
                : list.FirstOrDefault(p => p.Id == open.Id)
                    ?? (await till.Counter.SearchAsync(open.Sku)).FirstOrDefault(p => p.Id == open.Id);
            // Only the answer to the latest question is kept; an older one that comes late is dropped.
            if (asked != _asked)
                return;
            (_found, _listFor) = (list, typed);
            if (open is null || _chosen?.Id != open.Id)
                return;
            _latest = now;
            if (now is not null && (!cashier.May(Permissions.WriteProducts) || (_settled && _price.Length == 0)))
                _chosen = now;
        });
        if (!worked && asked == _asked)
            _found = null;
    }

    protected override void Render()
    {
        using (Content("Prices").Direction(Axis.Row))
        {
            using (Column().Share())
            {
                using (Row().MinHeight(64).PadX(24).Gap(14).ItemsCenter().Fill(Colors.Surface).KeepSize())
                    SearchField(_search, "Find a product by name, SKU or barcode", id: "search")
                        .Grow()
                        .MinHeight(48)
                        .FontSize(18)
                        .Border(FocusIsIn("search") ? 2 : 1, FocusIsIn("search") ? Colors.Accent : Colors.FieldBorder)
                        .OnFocusChange(FocusMovedCommand)
                        .OnChange(SearchCommand)
                        .OnKey(Keys.Enter, FirstCommand);
                Divider();
                Products();
            }
            Box().Width(1).Fill(Colors.Border).KeepSize();
            using (Column(role: Role.Complementary, label: "Change a price").Width(ByWidth(1200, 360, 400)).Fill(Colors.Surface))
            {
                using (Column(id: "price-panel").Grow().MinHeight(0).ScrollY())
                    Panel();
                SaveBar();
            }
        }
    }

    private void Products()
    {
        if (_found is null || _listFor != _search.Value)
            return;
        if (_found.Count == 0)
        {
            using (Column().Grow().ItemsCenter().Justify(Justify.Center).Gap(8))
            {
                Text("No product matches").Heading().Bold();
                Text("Try part of its name, or scan it.").Muted();
            }
            return;
        }
        using (ListBox(label: "Products").Grow().MinHeight(0).ScrollY())
            foreach (var (row, product) in _found.Index())
            {
                using (
                    ListItem(product.Id == _chosen?.Id, ChooseCommand(product), id: product.Id)
                        .MinHeight(60)
                        .PadX(24)
                        .Gap(16)
                        .ItemsCenter()
                        .Radius(0)
                        .KeepSize()
                )
                {
                    using (Column().Grow().MinWidth(0))
                    {
                        Text(product.Name).Bold().Ellipsis();
                        Text(product.Sku).Small().Muted();
                    }
                    Text(product.Price is { } price ? Money.ToDecimal(price) : "No price").FontSize(17).Bold();
                    Text(Look.Each(product.Unit)).Small().Muted().MinWidth(48);
                }
                Divider(id: row);
            }
    }

    [Command]
    private void Search() => Refresh();

    [Command]
    private async void First()
    {
        // Enter picks from the answer to what is typed now, asked for here if it has not come yet.
        if (_listFor != _search.Value)
        {
            await ReadAsync();
            Invalidate();
        }
        if (_listFor == _search.Value && _found is [var first, ..])
            Choose(first);
    }

    [Command]
    private void Choose(FoundProduct product)
    {
        (_chosen, _latest, _refused, _settled) = (product, null, false, false);
        Clear();
        Problem = _priceProblem = _reasonProblem = null;
        if (cashier.May(Permissions.WriteProducts) && Online)
            Focus("price");
    }
}
