using Shopper.Desktop.Selling;
using Shopper.Domain;

namespace Shopper.Desktop.Features.Stock;

public sealed partial class StockPage
{
    private readonly TextEditor _search = new() { MaxLength = 80 };
    private IReadOnlyList<FoundProduct>? _products;

    private void Form()
    {
        Shortcut(Keys.F2, FindCommand);
        Shortcut(Keys.F5, SaveCommand);
        using (Row().Grow().MinHeight(0))
        {
            using (Column().Share().Pad(24).Gap(16))
            {
                Text(Counting ? "Count on the shelf" : "Receive a delivery").Heading().Bold();
                SearchField(_search, "Scan, or type a product name or SKU", id: "stockSearch")
                    .MinHeight(48)
                    .FillWidth()
                    .FontSize(18)
                    .Border(FocusIsIn("stockSearch") ? 2 : 1, FocusIsIn("stockSearch") ? Colors.Accent : Colors.FieldBorder)
                    .OnFocusChange(FocusMovedCommand)
                    .OnChange(SearchCommand)
                    .OnKey(Keys.Enter, FirstCommand);
                Products();
            }
            Box().Width(1).Fill(Colors.Border).KeepSize();
            using (Column().Width(ByWidth(1200, 420, 480)).Fill(Colors.Surface).Pad(20).Gap(12))
            {
                Text(Counting ? "Items counted" : "Items received").Heading().Bold();
                if (!Counting)
                {
                    using (Row().Gap(12))
                    {
                        using (Field("Supplier (optional)", null, id: "supplier").Share())
                            Entry(_supplier, "supplier");
                        using (Field("Invoice (optional)", null, id: "invoice").Share())
                            Entry(_invoice, "invoice");
                    }
                }
                ProblemBanner();
                if (Current.Chosen is { } product)
                    QuantityField(product);
                Lines();
                Button(
                        Busy ? "Saving…"
                            : Counting ? "Save count · F5"
                            : "Save delivery · F5",
                        SaveCommand,
                        ButtonKind.Primary
                    )
                    .FillWidth()
                    .MinHeight(52)
                    .Disabled(Busy);
            }
        }
    }

    private void Products()
    {
        if (_products is null)
            return;
        if (_products.Count == 0)
            Text("No product matches").Muted();
        using (ListBox(label: "Products").Grow().MinHeight(0).ScrollY())
            foreach (var product in _products)
            {
                var chosen = product.Id == Current.Chosen?.Id;
                using (
                    ListItem(chosen, ChooseCommand(product), id: product.Id)
                        .MinHeight(64)
                        .PadX(16)
                        .Gap(12)
                        .ItemsCenter()
                        .BorderStart(4, Edge(chosen))
                        .KeepSize()
                )
                {
                    using (Column().Grow().MinWidth(0))
                    {
                        Text(product.Name).Bold().Ellipsis();
                        Text(product.Sku).Small().Muted();
                    }
                    Text(product.Unit).Muted();
                }
            }
    }

    private void QuantityField(FoundProduct product)
    {
        Text(product.Name).Bold().Wrap();
        using (Row().Gap(12).ItemsEnd())
        {
            using (Field(Current.Caption, null, id: "amount").Share())
                Entry(Current.Amount, "amount").OnKey(Keys.Enter, AddCommand).OnKey(Keys.Escape, FindCommand);
            Button(Current.Lines.ContainsKey(product.Id) ? "Update" : "Add", AddCommand).MinHeight(48);
        }
    }

    private void Lines()
    {
        if (Current.Lines.Count == 0)
        {
            using (Column().Grow().ItemsCenter().Justify(Justify.Center).Gap(8))
            {
                if (Current.Chosen is null)
                {
                    Text(Counting ? "Nothing counted yet" : "Nothing received yet").Bold();
                    Text("Choose a product and enter its quantity.").Muted();
                }
                else
                    Text("Press Enter to add this item.").Muted();
            }
            return;
        }
        using (Column().Grow().MinHeight(0).ScrollY())
            foreach (var (product, amount, _) in Current.Lines.Values)
                using (Row(id: product.Id).MinHeight(56).PadY(6).Gap(12).ItemsCenter().KeepSize())
                {
                    using (Column().Share().Gap(4).ItemsStart())
                    {
                        Text(product.Name).FillWidth().Wrap();
                        if (Counting && _moved.Contains(product.Id))
                            Badge("Count again", NoticeKind.Warning);
                    }
                    Text($"{Quantity.Format(amount)} {product.Unit}").Bold();
                    Button("Remove", RemoveCommand(product), ButtonKind.Ghost, label: $"Remove {product.Name}").MinHeight(44);
                }
    }
}
