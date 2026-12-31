using Shopper.Desktop.Selling;

namespace Shopper.Desktop.Features.Prices;

/// <summary>Where and when a new price applies, and what happens when somebody else changed the price first.</summary>
public sealed partial class PricesPage
{
    /// <summary>A whole-shop price is being changed for this branch only.</summary>
    private bool _branchOnly;
    private readonly DateState _day = new(null);
    private readonly TimeState _time = new((TimeOnly?)null);
    private bool _later;
    private string? _startProblem;

    private bool Newer => _latest is { } now && _chosen is { } open && now.Id == open.Id && now.PriceVersion != open.PriceVersion;

    /// <summary>After a save the till is only waiting to hear its own change back, which is nothing to warn about.</summary>
    private bool Moved => _refused || (Newer && !_settled);

    /// <summary>Ghana keeps UTC all year, so the time typed is the UTC time.</summary>
    private DateTimeOffset? From =>
        _later && _day.Date is { } day && _time.Time is { } time ? new DateTimeOffset(day.ToDateTime(time), TimeSpan.Zero) : null;

    /// <summary>A branch with its own price does not follow the shop's, so changing the shop's here would do nothing here.</summary>
    private bool ThisBranch(FoundProduct product) => product.BranchPrice || _branchOnly;

    private void Where(FoundProduct product)
    {
        if (product.BranchPrice)
        {
            Text("Changes this branch only. Other branches keep their prices.").Muted().Wrap();
            return;
        }
        using (Segmented(label: "Where it applies").FillWidth().Fill(Colors.Background).Border(1, Colors.Border))
        {
            Outlined(Segment("Whole shop", !_branchOnly, OnlyHereCommand(false)), !_branchOnly);
            Outlined(Segment("This branch", _branchOnly, OnlyHereCommand(true)), _branchOnly);
        }
    }

    [Command]
    private void OnlyHere(bool branchOnly) => _branchOnly = branchOnly;

    private void Starts()
    {
        using (Segmented(label: "When it starts").FillWidth().Fill(Colors.Background).Border(1, Colors.Border))
        {
            Outlined(Segment("Now", !_later, StartCommand(false)), !_later);
            Outlined(Segment("Later", _later, StartCommand(true)), _later);
        }
        if (!_later)
            return;
        using (Row().Gap(12).ItemsStart())
        {
            using (Field("Starts on", _startProblem, id: "starts-day").Share())
                DateField(_day).FillWidth().MinHeight(48);
            using (Field("At, Ghana time", id: "starts-time").Share())
                TimeField(_time).FillWidth().MinHeight(48);
        }
        Text("Every till switches at this moment, even with no connection.").Small().Muted().Wrap();
    }

    [Command]
    private void Start(bool later)
    {
        (_later, _startProblem) = (later, null);
        if (later)
            Focus("starts-day");
    }

    /// <summary>Goes on from the price as it is now. What was typed stays, compared with the new price.</summary>
    [Command]
    private async void UseLatest()
    {
        till.Nudge();
        await ReadAsync();
        if (Newer)
            // A change meant for this branch stays one, even if the branch's own price has since ended.
            (_branchOnly, _chosen, _refused) = (ThisBranch(_chosen!), _latest, false);
        else if (_refused && Problem is null)
            Problem = "The new price has not reached this till yet. Try again in a moment.";
        Focus("price");
        Invalidate();
    }

    private void Clear()
    {
        _price.SetText("");
        _reason.SetText("");
        (_day.Date, _time.Time) = (null, null);
        (_later, _startProblem, _branchOnly) = (false, null, false);
    }
}
