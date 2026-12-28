using Shopper.Desktop.Selling;
using Shopper.Desktop.Sync;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Selling;

/// <summary>
/// Where a cashier spends the day: goods on the left, money on the right, and a scan box that is always ready. Every
/// key is one hand's work, and nothing here waits for the network.
/// </summary>
public sealed partial class CounterPage(Till till, Cashier cashier) : TillPage
{
    private readonly TextState _loose = new();
    private BasketView _basket = BasketView.Empty;
    private Guid? _selected;

    /// <summary>The sale just finished, until the next one starts.</summary>
    private ReceiptDocument? _finished;

    /// <summary>For "what was my change?", asked once the receipt has already left the screen.</summary>
    private ReceiptDocument? _last;

    private IReadOnlyList<QuotedLine> Lines => _basket.Quote.Lines;
    private QuotedLine? Selected => Lines.FirstOrDefault(l => l.Draft.Id == _selected);

    /// <summary>Reads the basket again: on arrival, and when prices change under it.</summary>
    public async void Refresh(bool arrived)
    {
        await TryAsync(async () => Show(await till.Counter.ReadAsync(cashier)));
        if (arrived && _finished is null)
            Focus("scan");
        Invalidate();
    }

    protected override void Render()
    {
        Shortcuts();
        // A scanner types wherever the focus happens to be. What lands on nothing goes to the scan box.
        using (Content("Checkout").Focusable().OnText(_loose, LooseCommand).Direction(Axis.Row))
        {
            using (Column().Share())
            {
                if (_finished is { } receipt)
                    Finished(receipt);
                else
                {
                    ScanBox();
                    Basket();
                    Hints();
                }
            }
            Box().Width(1).Fill(Colors.Border).KeepSize();
            using (
                Column(id: "payment", role: Role.Complementary, label: "Payment")
                    .Width(ByWidth(1200, 360, 400))
                    .Fill(Colors.Surface)
                    .ScrollY()
            )
                if (_finished is { } done)
                    Change(done);
                else
                    Payment();
            if (_emptying)
                Confirm(
                    "Empty the basket?",
                    "Everything scanned for this customer comes off.",
                    "Empty it",
                    EmptyCommand,
                    KeepCommand
                );
        }
    }

    /// <summary>v1's keys, so nobody has to learn their job again.</summary>
    private void Shortcuts()
    {
        Shortcut(Keys.F2, ScanCommand);
        Shortcut(Keys.F4, QuantityCommand);
        Shortcut(Keys.F5, PayCommand);
        Shortcut(Keys.F11, AskToEmptyCommand);
        Shortcut(Keys.D1, KeyModifiers.Alt, MethodCommand(TenderKinds.Cash));
        Shortcut(Keys.D3, KeyModifiers.Alt, MethodCommand(TenderKinds.Card));
    }

    private void Show(BasketView next)
    {
        // Two quick scans finish in order, but a refresh may arrive between them with an older basket.
        if (next.Revision != 0 && next.Revision < _basket.Revision && next.Quote.Lines.Count > 0)
            return;
        _basket = next;
        if (next.Touched is { } touched)
            _selected = touched;
        if (Selected is null)
            _selected = Lines.LastOrDefault()?.Draft.Id;
    }

    private async Task ChangeAsync(Func<Task<BasketView>> change)
    {
        await TryAsync(async () => Show(await change()));
        Invalidate();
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

    /// <summary>Leaves the finished sale on screen until there is something else to do, then gets out of the way.</summary>
    private void NextCustomer()
    {
        _finished = null;
        Problem = null;
    }

    private bool Ready => till.Status.Ready || till.Status.Server is ServerState.Online;
}
