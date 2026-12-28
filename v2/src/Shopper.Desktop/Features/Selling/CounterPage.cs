using Shopper.Desktop.Selling;
using Shopper.Desktop.Sync;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Selling;

/// <summary>
/// Where a cashier spends the day: goods on the left, money on the right, and a scan box that is always ready. Every
/// key is one hand's work, and a sale in cash or by card never waits for the network.
/// </summary>
public sealed partial class CounterPage(Till till, Cashier cashier, Action<string> say) : TillPage
{
    private readonly TextState _loose = new();
    private BasketView _basket = BasketView.Empty;
    private Guid? _selected;

    /// <summary>What has to be answered before the sale goes on.</summary>
    private View? _over;

    /// <summary>The sale just finished, until the next one starts.</summary>
    private ReceiptDocument? _finished;

    /// <summary>For "what was my change?", asked once the receipt has already left the screen.</summary>
    private ReceiptDocument? _last;

    private IReadOnlyList<QuotedLine> Lines => _basket.Quote.Lines;
    private QuotedLine? Selected => Lines.FirstOrDefault(l => l.Draft.Id == _selected);

    /// <summary>Reads the basket again: on arrival, when prices change under it, and when a MoMo payer has answered.</summary>
    public async void Refresh(bool arrived)
    {
        // Before anything is read: what is scanned while the basket loads must still land in the box.
        if (arrived)
            Focus(_finished is null ? "scan" : "next");
        var (waiting, gross) = (_basket.Waiting, _basket.Quote.Totals.Gross);
        await TryAsync(ReadAsync);
        // Only the answer it was waiting for finishes a sale by itself, and only at the total they said yes to.
        if (waiting && _basket.Quote.Totals.Gross == gross)
            await FinishPaidAsync();
        // A customer added here has reached the server, or the server is back.
        if (_basket.Customer is not null && _account is null)
            LearnAccount();
        // The payer was just sent a code: the next thing typed is what they read out.
        if (MoneyBox == "code" && FocusIsIn("payment"))
            Focus("code");
        Invalidate();
    }

    private async Task ReadAsync()
    {
        Show(await till.Counter.ReadAsync(cashier));
        _held = await till.Counter.HeldAsync(cashier);
        _free = await till.Counter.FreeMomoAsync(cashier);
        await LookForPrinterAsync(till);
    }

    protected override void Render()
    {
        if (_over is null && !_naming)
            Shortcuts();
        // A scanner types wherever the focus happens to be. What lands on nothing goes to the scan box.
        using (Content("Checkout").Focusable().OnText(_loose, LooseCommand).Direction(Axis.Row))
        {
            using (Column().Share())
            {
                if (_finished is { } receipt)
                    using (Column().Grow().Pad(24).ItemsCenter().ScrollY())
                        Paper(receipt);
                else
                {
                    ScanBox();
                    Buyer();
                    Basket();
                    Hints();
                }
            }
            Box().Width(1).Fill(Colors.Border).KeepSize();
            using (
                Column(id: "payment", role: Role.Complementary, label: "Payment")
                    .Width(ByWidth(1200, 360, 400))
                    .Fill(Colors.Surface)
            )
                if (_finished is { } done)
                    Change(done);
                else
                    Payment();
            if (_over is { } dialog)
                Place(dialog);
            Naming();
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
        Shortcut(Keys.F6, HoldCommand);
        Shortcut(Keys.F7, HeldCommand);
        Shortcut(Keys.F11, AskToEmptyCommand);
        foreach (var way in Ways())
            Shortcut(way.Key, KeyModifiers.Alt, MethodCommand(way.Kind));
        Shortcut(Keys.U, KeyModifiers.Alt, WhoCommand);
        Shortcut(Keys.E, KeyModifiers.Alt, CorrectCommand);
        Shortcut(Keys.R, KeyModifiers.Alt, _finished is null ? DetachCommand : PrintCommand);
        Shortcut(Keys.A, KeyModifiers.Alt, AccountCommand);
    }

    private void Show(BasketView next)
    {
        // Two quick scans finish in order, but a refresh may arrive between them with an older basket.
        if (next.Id == _basket.Id && next.Revision < _basket.Revision)
            return;
        var before = _basket.Customer?.Id;
        _basket = next;
        if (next.Touched is { } touched)
            _selected = touched;
        if (Selected is null)
            _selected = Lines.LastOrDefault()?.Draft.Id;
        if (next.Customer?.Id != before)
        {
            // The number that would ring was the last customer's.
            _phone.SetText(_method == TenderKinds.Momo ? next.Customer?.Fields.Phone ?? "" : "");
            LearnAccount();
        }
        KeepWay();
    }

    /// <summary>The way chosen may have gone with the customer, or with what is known of their account.</summary>
    private void KeepWay()
    {
        if (Ways().All(way => way.Kind != _method))
            _method = TenderKinds.Cash;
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

    private void Ask(View dialog, string focus)
    {
        _over = dialog;
        Focus(focus);
        Invalidate();
    }

    /// <summary>Where the keyboard goes once an answer is in, unless something else was opened while it was waited for.</summary>
    private void GoOn(string to)
    {
        if (_over is null && !_naming && !_emptying)
            Focus(to);
    }

    private void Answered()
    {
        _over = null;
        Focus("scan");
        Invalidate();
    }

    private bool Ready => till.Status.Ready || till.Status.Server is ServerState.Online;
}
