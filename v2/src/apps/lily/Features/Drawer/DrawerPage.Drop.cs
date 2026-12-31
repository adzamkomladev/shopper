using Shopper.Domain;

namespace Shopper.Desktop.Features.Drawer;

/// <summary>Cash on its way to the safe.</summary>
public sealed partial class DrawerPage
{
    private readonly TextEditor _amount = new() { MaxLength = 12 };
    private readonly TextEditor _why = new() { MaxLength = 200 };
    private bool _noSale;
    private bool _dropping;
    private string? _amountProblem;

    /// <summary>From any screen. A till whose drawer is counted already says so instead.</summary>
    public async void OpenDrop(bool noSale)
    {
        if (_counting || _dropping || Busy)
            return;
        _earlier = false;
        await ReadAsync();
        if (!Counted && May)
            Drop(noSale);
        else
            FocusFirst();
        Invalidate();
    }

    private void Dropping()
    {
        if (!_dropping)
            return;
        using (Dialog().Width(420).Pad(24).Gap(16).OnDismiss(LeaveDropCommand))
        {
            DialogTitle(_noSale ? "Open without a sale" : "Take cash out");
            if (!_noSale)
                using (Field("How much, GH₵", _amountProblem, id: "drop"))
                    Entry(_amount, "drop", "0.00", 56).OnKey(Keys.Enter, TakeCommand);
            using (Field("What for?", _noSale ? _amountProblem : null, _noSale ? "Required" : "Optional", id: "why"))
                Entry(_why, "why", _noSale ? "Make change" : "To the safe").OnKey(Keys.Enter, TakeCommand);
            using (Row().Gap(8))
            {
                Button("Cancel", LeaveDropCommand).MinHeight(48);
                Spacer();
                Button(_noSale ? "Open drawer" : "Take it out", TakeCommand, ButtonKind.Primary).MinHeight(48).Disabled(Busy);
            }
        }
    }

    [Command]
    private void Drop(bool noSale)
    {
        (_dropping, _amountProblem, Problem) = (true, null, null);
        _noSale = noSale;
        _amount.SetText("");
        _why.SetText("");
        Focus(noSale ? "why" : "drop");
    }

    [Command]
    private void LeaveDrop()
    {
        _dropping = false;
        FocusFirst();
    }

    [Command]
    private async void Take()
    {
        if (Busy)
            return;
        if (_noSale)
        {
            if (await OnceAsync(() => till.Printing.NoSaleAsync(cashier, _why.Value)))
            {
                say("Drawer request sent");
                LeaveDrop();
            }
            else
            {
                (_amountProblem, Problem) = (Problem, null);
                Focus("why");
            }
            Invalidate();
            return;
        }
        if (!Money.TryParse(_amount.Value, out var amount))
        {
            _amountProblem = "Type the amount, for example 200.00.";
            Focus("drop");
            return;
        }
        if (await OnceAsync(() => till.Shifts.DropAsync(cashier, amount, _why.Value)))
        {
            say($"{Money.Format(amount)} taken out of the drawer");
            LeaveDrop();
            await ReadAsync();
        }
        else
        {
            (_amountProblem, Problem) = (Problem, null);
            Focus("drop");
        }
        Invalidate();
    }
}
