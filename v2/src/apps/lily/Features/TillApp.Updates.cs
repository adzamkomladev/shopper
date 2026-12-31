using Shopper.Desktop.Printing;

namespace Shopper.Desktop.Features;

public sealed partial class TillApp
{
    private PrintJob? _told;
    private (string?, int, int) _heard;

    /// <summary>Sales, prices or the connection changed. New prices and MoMo answers also reach the basket on screen.</summary>
    [Command]
    private void Synced()
    {
        var heard = (_till?.Status.Cursor, _till?.Status.News ?? 0, _till?.Status.Blocked ?? 0);
        if (heard == _heard)
            return;
        _heard = heard;
        _counter?.Refresh(arrived: false);
        _prices?.Refresh();
        _sales?.Refresh();
        if (_at == Screen.Stock)
            _stock?.Refresh();
        else if (_at == Screen.Shift)
            _drawer?.Refresh();
    }

    /// <summary>A paper came out, or did not. When the screen it belongs to is gone, whoever is at the till is told here.</summary>
    [Command]
    private void Printed()
    {
        if (_till?.Printing.Last is not { Outcome: PrintOutcome.Failed } job || job == _told)
            return;
        _told = job;
        var shown = job.Paper is { } paper && (_at == Screen.Sales ? _sales?.Shows(paper) : _counter?.Shows(paper)) == true;
        if (!shown)
            _toasts.Show(
                job.Paper is null ? job.Problem! : $"{job.Paper} did not print. {job.Problem}",
                NoticeKind.Error,
                timeout: 12
            );
    }
}
