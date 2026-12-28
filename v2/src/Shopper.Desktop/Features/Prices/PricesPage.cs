using Shopper.Contracts;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Sync;
using Shopper.Domain;
using Shopper.Domain.Access;

namespace Shopper.Desktop.Features.Prices;

/// <summary>
/// Look up a price, and change it if your role allows. A price belongs to the whole shop, so the change needs the server;
/// every till hears of it at once, this one included.
/// </summary>
public sealed partial class PricesPage(Till till, Cashier cashier, Action<string> saved) : TillPage
{
    private readonly TextEditor _search = new() { MaxLength = 80 };
    private readonly TextEditor _price = new() { MaxLength = 12 };
    private readonly TextEditor _reason = new() { MaxLength = PriceRules.LongestReason };
    private IReadOnlyList<FoundProduct>? _found;
    private FoundProduct? _chosen;
    private string? _priceProblem;
    private string? _reasonProblem;

    private bool Online => till.Status.Server == ServerState.Online;

    public async void Refresh()
    {
        await TryAsync(async () => _found = await till.Counter.SearchAsync(_search.Value));
        _chosen = _found?.FirstOrDefault(p => p.Id == _chosen?.Id) ?? _chosen;
        Invalidate();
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
            using (
                Column(role: Role.Complementary, label: "Change a price")
                    .Width(ByWidth(1200, 360, 400))
                    .Fill(Colors.Surface)
                    .ScrollY()
            )
                Panel();
        }
    }

    private void Products()
    {
        if (_found is null)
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
    private void First()
    {
        if (_found is [var first, ..])
            Choose(first);
    }

    [Command]
    private void Choose(FoundProduct product)
    {
        _chosen = product;
        _price.SetText("");
        _reason.SetText("");
        Problem = _priceProblem = _reasonProblem = null;
        if (cashier.May(Permissions.WriteProducts) && Online)
            Focus("price");
    }
}
