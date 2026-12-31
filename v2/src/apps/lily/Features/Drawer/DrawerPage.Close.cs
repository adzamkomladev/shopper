using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Shifts;

namespace Shopper.Desktop.Features.Drawer;

/// <summary>After the count: a manager for a large difference, the close itself, and the shifts closed before.</summary>
public sealed partial class DrawerPage
{
    private readonly TextEditor _pin = new() { MaxLength = 12, Filter = TextFilter.Number };
    private List<Manager> _managers = [];
    private Guid? _manager;
    private string? _pinProblem;
    private List<ClosedShift>? _closed;

    private void Deciding()
    {
        using (Column().Grow().MinHeight(0).ScrollY().Pad(24).ItemsCenter())
        using (Column().Width(560).Gap(16))
        {
            Text("The drawer is counted").Title().Bold();
            if (_decision is not { } decision)
            {
                ProblemBanner();
                Text("Someone who may close a shift has to sign in and close this one before the till sells again.").Wrap();
                return;
            }
            Shortcut(Keys.F5, CloseCommand);
            if (decision.NeedsManager)
                Text($"The count is more than {Money.Format(decision.Threshold)} away from what was expected.").Wrap();
            else
                Text("The count is within the shop's limit. Close the shift to finish.").Wrap();
            if (decision.Variances is { } variances)
                Differences(variances);
            if (decision.NeedsManager)
                Approval();
            ProblemBanner();
            Button(Busy ? "Closing…" : "Close the shift", CloseCommand, ButtonKind.Primary)
                .FillWidth()
                .MinHeight(60)
                .FontSize(18)
                .Tooltip("F5")
                .Disabled(Busy);
        }
    }

    private void Approval()
    {
        using (Column(role: Role.Group, label: "Manager’s approval").Pad(16).Gap(12).Fill(Colors.Well).Radius(8))
        {
            Text("A manager has to allow this difference.").Bold().Wrap();
            if (_managers.Count == 0)
            {
                Text("This till does not know any manager’s PIN yet. Connect it to the shop’s server once.").Small().Wrap();
                return;
            }
            using (RadioGroup(id: "approval-manager", label: "Manager").Gap(4))
                foreach (var manager in _managers)
                {
                    var choice = Radio(manager.Name, manager.Id == _manager, WhoCommand(manager), id: manager.Id)
                        .MinHeight(44)
                        .ItemsCenter()
                        .OnFocusChange(FocusMovedCommand);
                    if (FocusIsIn(manager.Id))
                        choice.Border(2, Colors.Accent);
                }
            using (Field("Their PIN", _pinProblem, id: "pin"))
                PasswordField(_pin, "").FillWidth().MinHeight(48).FontSize(20).OnKey(Keys.Enter, CloseCommand);
        }
    }

    [Command]
    private void Who(Manager manager)
    {
        _manager = manager.Id;
        _pinProblem = null;
        _pin.SetText("");
        Focus("pin");
    }

    [Command]
    private async void Close()
    {
        if (Busy || _decision is not { } decision)
            return;
        _pinProblem =
            !decision.NeedsManager || _managers.Count == 0 ? null
            : _manager is null ? "Choose the manager first."
            : _pin.Length == 0 ? "The manager types their PIN."
            : null;
        if (_pinProblem is not null)
        {
            FocusFirst();
            return;
        }
        ZReport? report = null;
        var (manager, pin) = decision.NeedsManager ? (_manager, _pin.Value) : (null, null);
        await OnceAsync(async () => report = await till.Shifts.CloseAsync(cashier, manager, pin));
        _pin.SetText("");
        if (report is not null)
        {
            till.Nudge();
            closed(this, report);
            return;
        }
        // Said at the box it is about.
        if (ProblemCode?.StartsWith("APPROVAL_", StringComparison.Ordinal) == true && _managers.Count > 0)
            (_pinProblem, Problem) = (Problem, null);
        await ReadAsync();
        FocusFirst();
        Invalidate();
    }

    private void Closed()
    {
        using (Column().Grow().MinHeight(0).ScrollY().Pad(24).Gap(24))
        {
            ProblemBanner();
            if (_closed is { Count: 0 })
                Text("No shift has been closed on this till yet.").Muted();
            foreach (var shift in _closed ?? [])
            {
                var (state, kind) = shift.Status switch
                {
                    "rejected" => ("Refused", NoticeKind.Error),
                    "sent" => ("Sent", NoticeKind.Success),
                    _ => ("Waiting to send", NoticeKind.Neutral),
                };
                var z = shift.Report;
                using (Column(id: z.ShiftId).Gap(12).KeepSize())
                {
                    using (Row().Gap(14).ItemsCenter())
                    {
                        Text($"{z.OpenedAt:dd MMM · HH:mm} to {z.ClosedAt:dd MMM yyyy · HH:mm}").Heading().Bold();
                        Spacer();
                        Badge(state, kind);
                    }
                    if (shift.Reason is { } reason)
                        Text(reason).Bold().Wrap();
                    Figures(z);
                }
            }
        }
    }
}
