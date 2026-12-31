using Shopper.Contracts;
using Shopper.Desktop.Registers;

namespace Shopper.Desktop.Features.Sales;

/// <summary>The manager who allows a return, by their own PIN.</summary>
public sealed partial class ReturnPage
{
    private bool _remote;
    private ApprovalAsk? _asked;
    private ApprovalView? _answer;

    private bool Matching =>
        _asked is not null
        && _preview is not null
        && _asked.Amount == _preview.Totals.Gross
        && _asked.Reason == _reason.Value.Trim()
        && _asked.Goods == ReturnGoods.Of(_preview);
    private bool Approved => Matching && _answer?.Status == "approved";

    private void Approval()
    {
        using (Column(role: Role.Group, label: "Manager’s approval").Pad(12).Gap(8).Fill(Colors.Well).Radius(8))
        {
            // One row, so the PIN below stays in sight above the refund button on a 768 px screen.
            Shortcut(Keys.R, KeyModifiers.Alt, RemoteCommand);
            using (Row().Gap(12).ItemsCenter())
            {
                if (!_remote || !Approved)
                    Text("A manager has to allow this return.").Bold().Wrap().Grow().MinWidth(0);
                Button(_remote ? "Use a PIN here" : "Ask remotely", RemoteCommand)
                    .MinHeight(44)
                    .KeepSize()
                    .Disabled(Busy)
                    .Tooltip("Alt+R");
            }
            if (_remote)
            {
                Shortcut(Keys.A, KeyModifiers.Alt, AskCommand);
                var state = Matching ? _answer?.Status : null;
                if (state is not null)
                    Text(
                            state switch
                            {
                                "approved" => "Approved. Press F5 to refund.",
                                "pending" => "Waiting for a manager.",
                                "declined" => $"Declined. {_answer?.DeclineReason}",
                                _ => "The request expired.",
                            }
                        )
                        .Wrap()
                        .Bold();
                if (!Approved)
                    Button(state == "pending" ? "Check answer" : "Ask a manager", AskCommand, id: "ask")
                        .FillWidth()
                        .MinHeight(44)
                        .Disabled(Busy || _preview is null)
                        .Tooltip("Alt+A");
                return;
            }
            if (_managers.Count == 0)
            {
                Text("This till does not know any manager’s PIN yet. Connect it to the shop’s server once.").Small().Wrap();
                return;
            }
            using (RadioGroup(label: "Manager").Gap(4))
                foreach (var manager in _managers)
                    Radio(manager.Name, manager.Id == _manager, WhoCommand(manager), id: manager.Id).MinHeight(44).ItemsCenter();
            using (Field("Their PIN", _pinProblem, id: "pin"))
                PasswordField(_pin, "").FillWidth().MinHeight(48).FontSize(20).OnKey(Keys.Enter, RefundCommand);
            Keypad(decimals: false, height: 44);
        }
    }

    [Command]
    private void Remote()
    {
        if (Busy)
            return;
        _remote = !_remote;
        _pin.SetText("");
        _pinProblem = Problem = null;
        Focus(_remote ? "ask" : "pin");
    }

    [Command]
    private async void Ask()
    {
        if (!_remote || Busy || _preview is null || Approved)
            return;
        if (_reason.Value.Trim().Length == 0)
        {
            _reasonProblem = "Say why, or tap a reason.";
            Focus("reason");
            return;
        }
        _reasonProblem = null;
        if (!Matching || _answer?.Status is "declined" or "expired")
        {
            _answer = null;
            _asked = new ApprovalAsk(
                "refund",
                _preview.Totals.Gross,
                _reason.Value.Trim(),
                Sold.Sale.Id,
                Sold.Sale.ReceiptNumber,
                Guid.CreateVersion7(),
                ReturnGoods.Of(_preview)
            );
        }
        await OnceAsync(async () => _answer = await till.Returns.RequestAsync(cashier, _asked!));
        Invalidate();
    }

    [Command]
    private void Who(Manager manager)
    {
        _manager = manager.Id;
        _pin.SetText("");
        Focus("pin");
    }
}
