using Shopper.Desktop.Selling;
using Shopper.Desktop.Stock;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Stock;

namespace Shopper.Desktop.Features.Stock;

public sealed partial class StockPage(Till till, Cashier cashier, Action<string> say) : TillPage
{
    private enum Mode
    {
        Count,
        Delivery,
        Records,
    }

    private sealed class Draft
    {
        public readonly Dictionary<Guid, (FoundProduct Product, long Amount, StockMark Since)> Lines = [];
        public readonly TextEditor Amount = new() { MaxLength = 32 };
        public FoundProduct? Chosen;

        /// <summary>Where stock stood when the product was chosen, so a sale while its quantity is typed comes after.</summary>
        public StockMark Since;
        public string Caption = "";
    }

    private readonly Draft _count = new();
    private readonly Draft _delivery = new();
    private readonly TextEditor _supplier = new() { MaxLength = 200 };
    private readonly TextEditor _invoice = new() { MaxLength = 200 };
    private Mode _mode = cashier.May(Permissions.WriteStock) ? Mode.Count : Mode.Records;
    private List<QueuedStock>? _records;
    private bool Counting => _mode == Mode.Count;
    private Draft Current => Counting ? _count : _delivery;

    /// <summary>A count or delivery that leaving would lose, down to a quantity typed but not entered.</summary>
    public bool Unsaved =>
        new[] { _count, _delivery }.Any(d => d.Lines.Count > 0 || (d.Chosen is not null && d.Amount.Value.Length > 0));

    public void Open() => Switch(_mode);

    public async void Refresh()
    {
        if (_mode != Mode.Records)
            return;
        await TryAsync(async () => _records = await till.Stock.ListAsync(cashier));
        Invalidate();
    }

    protected override void Render()
    {
        using (Content("Stock"))
        {
            using (Row().MinHeight(68).PadX(24).Gap(24).ItemsCenter().KeepSize().Fill(Colors.Surface))
            {
                Text("Stock").Heading().Bold();
                using (Segmented(label: "Stock activity").Width(420).Fill(Colors.Background).Border(1, Colors.Border))
                {
                    if (cashier.May(Permissions.WriteStock))
                    {
                        Choice("Count", Mode.Count, Keys.D1, "Alt+1");
                        Choice("Receive", Mode.Delivery, Keys.D2, "Alt+2");
                    }
                    if (cashier.May(Permissions.ReadStock))
                        Choice("Records", Mode.Records, Keys.D3, "Alt+3");
                }
                Spacer();
                Text(_mode == Mode.Records ? "F8   Send updates" : "F2   Find product").Small().Muted();
            }
            Divider();
            if (_mode == Mode.Records)
                Records();
            else
                Form();
        }
    }

    private void Choice(string name, Mode mode, int key, string hint)
    {
        Shortcut(key, KeyModifiers.Alt, SwitchCommand(mode));
        Outlined(Segment(name, mode == _mode, SwitchCommand(mode), id: name), mode == _mode).Tooltip(hint);
    }

    [Command]
    private void Switch(Mode mode)
    {
        if (Busy)
            return;
        _mode = mode;
        Problem = null;
        if (mode == Mode.Count)
            Recheck();
        if (mode == Mode.Records)
            Refresh();
        else if (Current.Chosen is not null)
            Focus("amount");
        else
            Find();
    }

    private void Records()
    {
        using (Column().Grow().MinHeight(0).ScrollY().Pad(24).Gap(12))
        {
            Text("Stock records on this till").Heading().Bold();
            if (!cashier.May(Permissions.WriteStock))
                Text("Your role can see stock records. A manager can count and receive goods.").Muted();
            ProblemBanner();
            if (_records is null)
            {
                if (Problem is null)
                    Spinner(label: "Reading stock records").Size(28);
                return;
            }
            if (_records.Count == 0)
                Text("No counts or deliveries on this till yet.").Muted();
            foreach (var record in _records)
            {
                var (state, kind) = record.Status switch
                {
                    "review" => ("Check items", NoticeKind.Warning),
                    "rejected" => ("Refused", NoticeKind.Error),
                    "sent" => ("Sent", NoticeKind.Success),
                    _ => ("Waiting to send", NoticeKind.Neutral),
                };
                using (Column(id: record.Id).Pad(20).Gap(8).Fill(Colors.Surface).Radius(8).KeepSize())
                {
                    using (Row().Gap(14).ItemsCenter())
                    {
                        Text(record.Kind == StockDocument.Count ? "Stock count" : "Delivery").Bold();
                        Text($"{record.CreatedAt:dd MMM yyyy · HH:mm}").Small().Muted();
                        Spacer();
                        Badge(state, kind);
                    }
                    Text(record.Items).Wrap();
                    if (record.Reason is { } reason)
                        Text(reason).Bold().Wrap();
                }
            }
        }
    }

    [Command]
    private async void Save()
    {
        if (Busy || (Current.Chosen is not null && !AddLine()))
            return;
        if (Current.Lines.Count == 0)
        {
            Problem = "Add a product first.";
            return;
        }
        var lines = Current.Lines.Select(line => (line.Key, line.Value.Amount)).ToList();
        if (
            !await OnceAsync(() =>
                Counting
                    ? till.Stock.CountAsync(cashier, lines, Marks())
                    : till.Stock.ReceiveAsync(cashier, lines, Optional(_supplier), Optional(_invoice))
            )
        )
            return;
        Current.Lines.Clear();
        if (!Counting)
        {
            _supplier.SetText("");
            _invoice.SetText("");
        }
        say($"{(Counting ? "Count" : "Delivery")} saved: {lines.Count} {(lines.Count == 1 ? "product" : "products")}");
        till.Nudge();
        Find();
    }

    private static string? Optional(TextEditor field) => string.IsNullOrWhiteSpace(field.Value) ? null : field.Value;
}
