using System.Globalization;
using Shopper.Contracts;
using Shopper.Sync;

namespace Shopper.Desktop.Features.Management;

/// <summary>
/// Everything that runs the shop apart from selling. The server says which sections and tasks this person has, so nothing is
/// offered that would be refused. It needs the server: these changes are never kept for later.
/// </summary>
/// <param name="proof">Who is asking: a cashier's session on this till, or a password sign-in.</param>
/// <param name="changed">Told after every change, so a till fetches it at once.</param>
public sealed partial class ManagementPage(ShopClient client, string proof, Action changed) : TillPage
{
    private const double TypingPause = 0.35;
    private const string SearchBox = "management-search";
    private static readonly string[] Dated =
    [
        "records",
        "reports",
        "products",
        "finance",
        "statements",
        "journal",
        "ageing",
        "integrity",
        "tax",
        "returns",
        "fiscal",
        "audit",
        "dead-stock",
    ];

    private readonly TextEditor _search = new() { MaxLength = 80 };
    private readonly DateState _day = new(null);
    private double _searchAt = double.PositiveInfinity;
    private DeskView? _view;
    private string _section = "";
    private int _page;
    private int _asked;
    private bool _loading;
    private bool _closed;

    private string Day => _day.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    private string Name => _view?.Sections.FirstOrDefault(s => s.Value == _section)?.Label ?? "Management";

    public void Open()
    {
        Refresh();
        ShowSection();
        Focus(_form?.First ?? SearchBox);
    }

    /// <summary>The list of sections is longer than a till's screen, so the chosen one is brought into sight.</summary>
    private void ShowSection()
    {
        if (_section.Length > 0)
            ScrollIntoView(SectionId(_section));
    }

    protected override void Render()
    {
        if (_form is null)
            Shortcuts();
        At(_searchAt, SearchCommand);
        using (Content("Management").Direction(Axis.Row).MinHeight(0))
        {
            Sections();
            Box().Width(1).Fill(Colors.Border).KeepSize();
            using (Column().Share().MinWidth(0))
            {
                Header();
                Divider();
                Notices();
                Rows();
                Pages();
            }
            if (_form is { } form)
                Place(form);
        }
    }

    private void Shortcuts()
    {
        Shortcut(Keys.F2, FindCommand);
        Shortcut(Keys.F5, RefreshCommand);
        Shortcut(Keys.PageUp, KeyModifiers.Ctrl, StepCommand(-1));
        Shortcut(Keys.PageDown, KeyModifiers.Ctrl, StepCommand(1));
        if (_page > 0)
            Shortcut(Keys.Left, KeyModifiers.Alt, TurnCommand(-1));
        if (_view?.More == true)
            Shortcut(Keys.Right, KeyModifiers.Alt, TurnCommand(1));
        foreach (var (at, action) in (_view?.Actions ?? []).Take(Numbers.Length).Index())
            Shortcut(Numbers[at].Key, KeyModifiers.Alt, StartCommand(action));
    }

    private async void Load()
    {
        await LoadAsync();
        if (!_closed)
            Invalidate();
    }

    /// <summary>The window is closing and its connection is already let go: nothing more is asked, shown or reported.</summary>
    internal static bool Gone(Exception problem) =>
        problem is ObjectDisposedException { ObjectName: { } name } && name.StartsWith("System.Net.Http");

    /// <summary>Only the answer to the latest question is shown; an older one that comes late is dropped.</summary>
    private async Task LoadAsync()
    {
        var asked = ++_asked;
        _loading = true;
        await TryAsync(async () =>
        {
            try
            {
                var view = await client.DeskAsync(
                    _section,
                    _search.Value.Trim(),
                    Day,
                    _page,
                    proof,
                    days: _section == DeadStock ? _days : null
                );
                if (asked != _asked)
                    return;
                (_view, _section) = (view, view.Section);
                // What the rows are for, as the server read it.
                if (view.Section == DeadStock)
                {
                    _days = view.Days;
                    _day.Date = DateOnly.TryParse(view.Day, CultureInfo.InvariantCulture, out var day) ? day : null;
                }
            }
            catch (Exception gone) when (Gone(gone))
            {
                _closed = true;
            }
            catch (Exception late) when (asked != _asked && late is ServerRefused or ServerUnreachable) { }
        });
        if (asked == _asked && !_closed)
            _loading = false;
    }

    [Command]
    private void Find() => Focus(SearchBox);

    [Command]
    private void Refresh() => Load();

    [Command]
    private void Typed() => _searchAt = Now + TypingPause;

    [Command]
    private void Search()
    {
        (_searchAt, _page) = (double.PositiveInfinity, 0);
        Load();
    }

    [Command]
    private void Today()
    {
        _day.Date = null;
        Search();
    }

    [Command]
    private void Pick(string section)
    {
        if (section == _section || _view is null)
            return;
        _search.SetText("");
        if (section == DeadStock || _section == DeadStock)
            _day.Date = null;
        (_section, _done) = (section, null);
        _view = _view with { Section = section, Description = "", Actions = [], Rows = [], More = false };
        ShowSection();
        Search();
    }

    /// <summary>The next section up or down, from anywhere on the page.</summary>
    [Command]
    private void Step(int by)
    {
        if (_view is not { Sections.Length: > 0 } view)
            return;
        var at = Array.FindIndex(view.Sections, s => s.Value == _section) + by;
        Pick(view.Sections[Math.Clamp(at, 0, view.Sections.Length - 1)].Value);
    }

    [Command]
    private void Turn(int by)
    {
        _page = Math.Max(0, _page + by);
        ScrollTo("management-rows", 0);
        Load();
    }
}
