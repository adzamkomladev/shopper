namespace Shopper.Desktop.Features.Management;

/// <summary>Dead stock: the day it is read as of, and how long a product must go unsold to count.</summary>
public sealed partial class ManagementPage
{
    private const string DeadStock = "dead-stock";
    private static readonly (int Days, string Label, string Id)[] Periods =
    [
        (30, "30 days", "days-30"),
        (60, "60 days", "days-60"),
        (90, "90 days", "days-90"),
    ];

    private int _days = 30;

    private void Period()
    {
        if (_section != DeadStock)
            return;
        using (Field("Days without sales", id: "days"))
        using (Segmented(label: "Choose the period").Width(360).Fill(Colors.Background).Border(1, Colors.Border))
            foreach (var (days, label, id) in Periods)
                Outlined(Segment(label, _days == days, SpanCommand(days), id: id), _days == days);
    }

    /// <summary>A new period starts at page one, and the rows of the old one are not left up as if they were its answer.</summary>
    [Command]
    private void Span(int days)
    {
        if (days == _days || _view is null)
            return;
        _days = days;
        _view = _view with { Rows = [], More = false };
        Search();
    }
}
