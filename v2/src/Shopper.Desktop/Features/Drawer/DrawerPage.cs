using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Shifts;

namespace Shopper.Desktop.Features.Drawer;

/// <summary>
/// The shift that is open here: cash to the safe, the count that ends it, and the shifts closed before it. Whoever may
/// not read reports is never shown what the drawer should hold.
/// </summary>
public sealed partial class DrawerPage(Till till, Cashier cashier, Action<string> say, Action<DrawerPage, ZReport> closed)
    : FiguresPage
{
    private bool _earlier;
    private Shift? _shift;
    private ShiftTotals? _totals;
    private ShiftDecision? _decision;

    private bool May => cashier.May(Permissions.OpenShift);
    private bool Counted => _shift?.Status == "declared";

    public async void Open()
    {
        _earlier = false;
        await ReadAsync();
        FocusFirst();
        Invalidate();
    }

    /// <summary>Sales came in or went up while this is on the screen.</summary>
    public async void Refresh()
    {
        if (_counting || Busy)
            return;
        await ReadAsync();
        Invalidate();
    }

    private async Task ReadAsync()
    {
        var before = (Problem, ProblemCode);
        await TryAsync(async () =>
        {
            var shift = await till.Shifts.CurrentAsync();
            var counted = shift?.Status == "declared";
            var totals = !counted && cashier.May(Permissions.ReadReports) ? await till.Shifts.ReportAsync(cashier) : null;
            var decision = counted && May ? await till.Shifts.CountedAsync(cashier) : null;
            var managers = decision?.NeedsManager == true ? await till.Approvals.ManagersAsync(Permissions.ApproveShift) : [];
            // A frame can be drawn during any wait above, so the screen changes all at once.
            (_shift, _totals, _decision, _managers) = (shift, totals, decision, managers);
            _manager ??= managers is [var only] ? only.Id : null;
            if (_earlier)
                _closed = await till.Shifts.ClosedAsync(cashier);
        });
        // Reading again must not wipe what the person has just been told.
        Problem ??= before.Problem;
    }

    private void FocusFirst()
    {
        if (_counting)
            Focus(FieldOf(0));
        else if (_decision?.NeedsManager == true && _manager is null && _managers.Count > 0)
            Focus("approval-manager");
        else if (_decision?.NeedsManager == true && _manager is not null)
            Focus("pin");
        else
            Focus("shift");
    }

    protected override void Render()
    {
        using (Content("Shift", id: "shift").Focusable())
        {
            using (Row().MinHeight(68).PadX(24).Gap(16).ItemsCenter().KeepSize().Fill(Colors.Surface))
            {
                Text("Shift").Heading().Bold();
                if (cashier.May(Permissions.ReadShifts))
                    using (Segmented(label: "Which shift").Width(280).Fill(Colors.Background).Border(1, Colors.Border))
                    {
                        Choice("This shift", false, Keys.D1, "Alt+1");
                        Choice("Closed shifts", true, Keys.D2, "Alt+2");
                    }
                Spacer();
                if (_shift is { } shift && !Below(1000))
                    Text($"Open since {shift.OpenedAt:dd MMM · HH:mm}").Small().Muted();
            }
            Divider();
            if (_earlier)
                Closed();
            else if (_counting)
                Counting();
            else
                CurrentShift();
            Dropping();
        }
    }

    private void Choice(string name, bool earlier, int key, string hint)
    {
        Shortcut(key, KeyModifiers.Alt, SwitchCommand(earlier));
        Outlined(Segment(name, earlier == _earlier, SwitchCommand(earlier), id: name), earlier == _earlier).Tooltip(hint);
    }

    private void CurrentShift()
    {
        if (Counted)
        {
            Deciding();
            return;
        }
        if (_shift is not null && May && !_dropping)
            Shortcut(Keys.F5, StartCountCommand);
        using (Column().Grow().MinHeight(0).ScrollY().Pad(24).Gap(16))
        {
            ProblemBanner();
            if (_shift is null)
            {
                if (Problem is null)
                    Spinner(label: "Reading this shift").Size(28);
                return;
            }
            if (May)
                using (Row().Gap(12).KeepSize())
                {
                    Button("Count the drawer", StartCountCommand, ButtonKind.Primary).MinHeight(56).Tooltip("F5");
                    Button("Cash drop", DropCommand(false)).MinHeight(56).Tooltip("Alt+K");
                    Button("No sale", DropCommand(true)).MinHeight(56).Tooltip("Alt+J");
                }
            if (_totals is { } totals)
                Figures(totals);
            else if (!cashier.May(Permissions.ReadReports))
                Text("When you finish, count the drawer and type what is there. Someone who may read reports sees the totals.")
                    .Muted()
                    .Wrap();
        }
    }

    [Command]
    private async void Switch(bool earlier)
    {
        if (Busy)
            return;
        (_earlier, Problem) = (earlier, null);
        await ReadAsync();
        if (!earlier)
            FocusFirst();
        Invalidate();
    }
}
