using Shopper.Desktop.Registers;
using Shopper.Desktop.Returns;
using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Sales;

/// <summary>What goes back to the customer, how, why, and who allowed it.</summary>
public sealed partial class ReturnPage
{
    private static readonly string[] Reasons = ["Damaged", "Expired", "Wrong item", "Changed their mind"];

    private readonly TextEditor _reason = new() { MaxLength = 500 };
    private readonly TextEditor _slip = new() { MaxLength = 100 };
    private readonly TextEditor _pin = new() { MaxLength = 12, Filter = TextFilter.Number };
    private string _method = TenderKinds.Cash;
    private Guid? _manager;
    private string? _reasonProblem;
    private string? _slipProblem;
    private string? _pinProblem;

    private void Refunding()
    {
        Typing = _pin;
        // Outside what scrolls: whoever approves this always sees how much it is.
        using (Column().Pad(20).PadTop(12).PadBottom(8).KeepSize())
            Worth();
        using (Column().Grow().MinHeight(0).ScrollY().Pad(20).PadTop(6).PadBottom(8).Gap(12))
        {
            using (Segmented(label: "How it goes back").FillWidth().Fill(Colors.Background).Border(1, Colors.Border))
            {
                Way("Cash", TenderKinds.Cash);
                if (ReturnDesk.PaidByMomo(Sold))
                    Way("MoMo", TenderKinds.Momo);
                Way("Card", TenderKinds.Card);
            }
            if (_method == TenderKinds.Card)
                using (Field("Reference on the refund slip", _slipProblem, "Use the slip for this exact refund", id: "slip"))
                    Entry(_slip, "slip").OnKey(Keys.Enter, RefundCommand);
            using (Field("Why it is coming back", _reasonProblem, id: "reason"))
                Entry(_reason, "reason").OnKey(Keys.Enter, RefundCommand);
            foreach (var pair in Reasons.Chunk(2))
                using (Row(id: pair[0]).Gap(8))
                    foreach (var reason in pair)
                        Button(reason, BecauseCommand(reason), id: reason)
                            .Share()
                            .PadX(0)
                            .FontSize(14)
                            .MinHeight(44)
                            .Focusable(false);
            if (found.NeedsManager)
                Approval();
        }
        using (Column().Pad(20).PadTop(8).PadBottom(12).Gap(8).KeepSize())
        {
            // Here and not above, where a refused PIN's reason could be scrolled out of sight.
            ProblemBanner();
            Button(
                    Busy ? "Saving…"
                        : _preview is { } preview ? Format($"Refund {Money.ToDecimal(preview.Total)}")
                        : "Refund",
                    RefundCommand,
                    ButtonKind.Primary
                )
                .FillWidth()
                .MinHeight(60)
                .FontSize(18)
                .Tooltip("F5")
                .Disabled(Busy || _preview is null || (_remote && !Approved));
        }
    }

    private void Way(string name, string kind) =>
        Outlined(Segment(name, _method == kind, MethodCommand(kind), id: kind), _method == kind);

    private void Worth()
    {
        using (Column().Gap(0))
        {
            Text(
                    _method switch
                    {
                        TenderKinds.Momo => "To give back by MoMo",
                        TenderKinds.Card => "To give back on the card machine",
                        _ => _preview is { CashRounding: not 0 } ? "To give back in cash, rounded" : "To give back in cash",
                    }
                )
                .Muted();
            Amount(_preview?.Total ?? 0, 46, "To give back");
            if (_preview is { AccountCredit: > 0 } account)
                Text($"{Money.ToDecimal(account.AccountCredit)} comes off what they owe").Small();
            if (_preview is { PointsReturned: > 0 } points)
                Text($"{points.PointsReturned:N0} points go back to them, worth {Money.ToDecimal(points.PointsValue)}").Small();
            if (_previewProblem is { } problem)
                Text(problem).Small().TextColor(Colors.Error).Wrap();
            else if (_preview is null)
                Text("Choose what is coming back.").Small().Muted();
        }
    }

    [Command]
    private async void Method(string kind)
    {
        _method = kind;
        await PreviewAsync();
        Focus(kind == TenderKinds.Card ? "slip" : "reason");
    }

    [Command]
    private void Because(string reason)
    {
        _reason.SetText(reason);
        _reasonProblem = null;
        Focus(
            _remote ? "ask"
            : found.NeedsManager ? "pin"
            : "reason"
        );
    }

    [Command]
    private async void Refund()
    {
        // What is still being typed changes what goes back: taken first, and the new amount is what the next press refunds.
        if (_editing is not null)
        {
            Typed();
            return;
        }
        if (_preview is null || Busy || (_remote && !Approved))
            return;
        _slipProblem =
            _method == TenderKinds.Card && _slip.Value.Trim().Length == 0 ? "Type the reference the machine printed." : null;
        _reasonProblem = _reason.Value.Trim().Length == 0 ? "Say why, or tap a reason." : null;
        _pinProblem =
            !_remote && found.NeedsManager && _managers.Count > 0 && _pin.Length == 0 ? "The manager types their PIN." : null;
        if ((_slipProblem ?? _reasonProblem ?? _pinProblem) is not null)
        {
            Focus(
                _slipProblem is not null ? "slip"
                : _reasonProblem is not null ? "reason"
                : "pin"
            );
            return;
        }
        var order = new ReturnOrder(
            _id,
            Taking,
            _method,
            _reason.Value.Trim(),
            _method == TenderKinds.Card ? _slip.Value.Trim() : null,
            found.NeedsManager && !_remote ? _manager : null,
            found.NeedsManager && !_remote ? _pin.Value : null,
            _remote ? _answer?.Id : null
        );
        ReceiptDocument? note = null;
        await OnceAsync(async () => note = await till.Returns.RefundAsync(cashier, found, order));
        _pin.SetText("");
        if (note is null)
        {
            // Said at the box it is about, which then comes into view.
            if (ProblemCode == "APPROVAL")
                _asked = null;
            if (!_remote && ProblemCode?.StartsWith("APPROVAL_", StringComparison.Ordinal) == true)
                (_pinProblem, Problem) = (Problem, null);
            // The sale grew too old for this, or its answer was lost, since the page was opened.
            if (ProblemCode is "APPROVAL_REQUIRED" or "REFUND_UNANSWERED")
                found = await till.Returns.AgainAsync(found);
            else if (ProblemCode is "SALE_CHANGED" or "REFUND_CONFLICT" or "REFUND_EXCEEDS_SALE")
                await ReadAgainAsync();
            await AskManagersAsync();
            Focus(
                found.Unanswered is not null ? "again"
                : _remote ? "ask"
                : found.NeedsManager ? "pin"
                : "reason"
            );
            Invalidate();
            return;
        }
        Finish(note);
    }

    private void Finish(ReceiptDocument note)
    {
        till.Nudge();
        done(note);
    }
}
