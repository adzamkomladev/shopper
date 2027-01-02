using Shopper.Desktop.Selling;
using Shopper.Desktop.Sync;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Selling;

/// <summary>The scan box stays ready while local cash and card sales continue without the network.</summary>
public sealed partial class CounterPage(Till till, Cashier cashier, Action<string> say, Action<CustomerView> face) : TillPage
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
                    if (_basket.Payments.Count > 0 || _free.Count > 0)
                        using (
                            Column(id: "payments", role: Role.Group, label: "Payments")
                                .MaxHeight(200)
                                .ScrollY()
                                .PadX(20)
                                .PadY(8)
                                .Gap(8)
                                .Fill(Colors.Surface)
                        )
                            Taken();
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
        LineKeys();
        Shortcut(Keys.F4, QuantityCommand);
        Shortcut(Keys.Enter, KeyModifiers.Ctrl, TenderCommand);
        Shortcut(Keys.F5, PayCommand);
        Shortcut(Keys.F6, HoldCommand);
        Shortcut(Keys.F7, HeldCommand);
        Shortcut(Keys.F9, WeighCommand);
        Shortcut(Keys.F11, AskToEmptyCommand);
        foreach (var way in Ways())
            Shortcut(way.Key, KeyModifiers.Alt, MethodCommand(way.Kind));
        Shortcut(Keys.U, KeyModifiers.Alt, WhoCommand);
        Shortcut(Keys.I, KeyModifiers.Alt, InvoiceCommand);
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
        _selected = next.Touched ?? _selected;
        if (Selected is null)
            _selected = Lines.LastOrDefault()?.Draft.Id;
        if (next.Touched is not null && _selected is { } line)
            ScrollIntoView(line);
        if (next.Customer?.Id != before)
        {
            // The number that would ring was the last customer's.
            _phone.SetText(_method == TenderKinds.Momo ? next.Customer?.Fields.Phone ?? "" : "");
            LearnAccount();
        }
        KeepWay();
        Face();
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

    /// <summary>Leaves the finished sale on screen until there is something else to do, then gets out of the way.</summary>
    private void NextCustomer()
    {
        _finished = null;
        Problem = null;
        Face();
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
