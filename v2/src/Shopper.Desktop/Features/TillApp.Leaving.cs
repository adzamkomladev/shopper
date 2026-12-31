namespace Shopper.Desktop.Features;

/// <summary>Signing out and closing the window, which both ask before unsaved work is thrown away.</summary>
public sealed partial class TillApp
{
    private enum Leaving
    {
        SignOut,
        Close,
    }

    private bool Unsaved => _stock?.Unsaved == true || _management?.Unsaved == true;

    private void AskToDiscard()
    {
        if (_leaving is not { } way)
            return;
        var stock = _stock?.Unsaved == true;
        using (Dialog().Width(480).Pad(24).Gap(16).OnDismiss(StayCommand))
        {
            DialogTitle(stock ? "Discard unsaved stock?" : "Discard unsaved changes?");
            if (stock)
                Text("The count or delivery on the Stock screen has not been saved.").Wrap();
            if (_management?.Unsaved == true)
                Text("The form open in Management has not been saved.").Wrap();
            using (Row().Gap(12))
            {
                Spacer();
                Button("Cancel", StayCommand).MinHeight(48);
                var action = way == Leaving.Close ? "Discard and close" : "Discard and sign out";
                Button(action, DiscardCommand, ButtonKind.Destructive).MinHeight(48);
            }
        }
    }

    /// <summary>A person closing the window is asked first. A computer shutting down is not held up.</summary>
    public override bool OnCloseRequested(UiContext ui, CloseReason reason)
    {
        if (_discarded || !Unsaved || reason is CloseReason.Shutdown or CloseReason.LogOff)
            return base.OnCloseRequested(ui, reason);
        _leaving = Leaving.Close;
        Invalidate();
        return false;
    }

    [Command]
    private void SignOut()
    {
        if (!Unsaved)
        {
            Leave();
            return;
        }
        _leaving = Leaving.SignOut;
        Invalidate();
    }

    [Command]
    private void Stay() => _leaving = null;

    [Command]
    private void Discard()
    {
        if (_leaving == Leaving.SignOut)
            Leave();
        else
        {
            _discarded = true;
            Context.Quit();
        }
    }

    private async void Leave()
    {
        if (_password is { } session)
        {
            LeavePassword(session);
            return;
        }
        if (_cashier is not { } leaving)
            return;
        AskWho();
        await _till!.SignIn.SignOutAsync(leaving);
    }
}
