using Shopper.Contracts;

namespace Shopper.Desktop.Features.Management;

/// <summary>How the page looks: sections down the side, the section's own tasks on top, and a card for each record.</summary>
public sealed partial class ManagementPage
{
    private static readonly (int Key, string Hint)[] Numbers =
    [
        (Keys.D1, "Alt+1"),
        (Keys.D2, "Alt+2"),
        (Keys.D3, "Alt+3"),
        (Keys.D4, "Alt+4"),
        (Keys.D5, "Alt+5"),
        (Keys.D6, "Alt+6"),
        (Keys.D7, "Alt+7"),
        (Keys.D8, "Alt+8"),
        (Keys.D9, "Alt+9"),
    ];

    /// <summary>Apart from the ids of tasks and boxes, which may use the same words.</summary>
    private static string SectionId(string section) => $"section-{section}";

    private void Sections()
    {
        using (
            ListBox(label: "Management sections")
                .Width(ByWidth(1200, 168, 208))
                .Pad(8)
                .Gap(2)
                .KeepSize()
                .MinHeight(0)
                .ScrollY()
                .Fill(Colors.Surface)
        )
            foreach (var section in _view?.Sections ?? [])
            {
                var chosen = section.Value == _section;
                using (
                    ListItem(chosen, PickCommand(section.Value), id: SectionId(section.Value))
                        .MinHeight(44)
                        .PadX(12)
                        .Tooltip("Ctrl+Page Up / Page Down")
                        .ItemsCenter()
                        .BorderStart(4, Edge(chosen))
                        .KeepSize()
                )
                    Text(section.Label).Bold(chosen).Wrap();
            }
    }

    private void Header()
    {
        using (Column().Pad(20).Gap(12).KeepSize().Fill(Colors.Surface))
        {
            using (Row().Gap(12).ItemsCenter())
            {
                Text(Name).Heading().Bold();
                Spacer();
                Button("Refresh", RefreshCommand, ButtonKind.Ghost).MinHeight(44).Tooltip("F5").Disabled(_loading);
            }
            if (_view?.Description is { Length: > 0 } description)
                Text(description).Muted().Wrap();
            using (Row().Gap(12).ItemsCenter())
            {
                SearchField(_search, "Search this section", id: SearchBox)
                    .Grow()
                    .MinHeight(48)
                    .FontSize(18)
                    .Border(FocusIsIn(SearchBox) ? 2 : 1, FocusIsIn(SearchBox) ? Colors.Accent : Colors.FieldBorder)
                    .OnFocusChange(FocusMovedCommand)
                    .OnChange(TypedCommand)
                    .OnKey(Keys.Enter, SearchCommand);
                if (Dated.Contains(_section))
                {
                    var asked = _section switch
                    {
                        "returns" => "Any day in the month",
                        DeadStock => "As of",
                        _ => "Day",
                    };
                    if (_section == DeadStock)
                        Text(asked).Muted().KeepSize();
                    DateField(_day, SearchCommand, label: asked).Width(176).MinHeight(48).Tooltip(asked);
                    Button("Today", TodayCommand).MinHeight(48);
                }
            }
            Period();
            if (_view?.Actions is { Length: > 0 } actions)
                using (Row().Gap(8).WrapItems())
                    foreach (var (at, action) in actions.Index())
                    {
                        var button = Button(
                                action.Label,
                                StartCommand(action),
                                at == 0 ? ButtonKind.Primary : ButtonKind.Standard,
                                id: action.Key
                            )
                            .MinHeight(48);
                        if (at < Numbers.Length)
                            button.Tooltip(Numbers[at].Hint);
                    }
        }
    }

    private void Rows()
    {
        using (Column(id: "management-rows").Grow().MinHeight(0).ScrollY().Pad(20).Gap(8))
        {
            if (_view is not { Rows.Count: > 0 } view)
            {
                Nothing();
                return;
            }
            foreach (var (at, row) in view.Rows.Index())
                using (Column(id: at).Pad(16).Gap(12).Fill(Colors.Surface).Border(1, Colors.Border).Radius(8).KeepSize())
                {
                    using (Row().Gap(16).ItemsStart())
                    {
                        using (Column().Grow().MinWidth(0).Gap(4))
                        {
                            Text(row.Title).Bold().Wrap();
                            if (row.Detail.Length > 0)
                                Text(row.Detail).Muted().Wrap();
                        }
                        if (row.Amount.Length > 0)
                            Text(row.Amount).Bold().Wrap().MaxWidth(240).KeepSize();
                    }
                    if (row.Actions.Length > 0)
                        using (Row().Gap(8).WrapItems())
                            foreach (var (which, action) in row.Actions.Index())
                                Button(
                                        action.Label,
                                        IsDownload(action) ? DownloadCommand(at) : ChangeCommand(row, which),
                                        id: action.Key,
                                        label: $"{action.Label} {row.Title}"
                                    )
                                    .MinHeight(44);
                }
        }
    }

    private void Nothing()
    {
        if (_loading)
        {
            for (var row = 0; row < 4; row++)
                Skeleton(id: row).Height(72).FillWidth();
            return;
        }
        if (Problem is not null || _view is null)
            return;
        using (Column().Grow().ItemsCenter().Justify(Justify.Center).Gap(8))
        {
            Text(_search.Length > 0 ? "Nothing matches your search" : "Nothing here yet").Heading().Bold();
            if (_search.Length > 0)
                Text("Try fewer letters, or clear the search.").Muted();
        }
    }

    private void Pages()
    {
        if (_page == 0 && _view?.More != true)
            return;
        Divider();
        using (Row().MinHeight(64).PadX(20).Gap(12).ItemsCenter().KeepSize().Fill(Colors.Surface))
        {
            Button("Previous page", TurnCommand(-1)).MinHeight(44).Tooltip("Alt+Left").Disabled(_page == 0 || _loading);
            Spacer();
            Text($"Page {_page + 1}").Muted();
            Spacer();
            Button("Next page", TurnCommand(1)).MinHeight(44).Tooltip("Alt+Right").Disabled(_view?.More != true || _loading);
        }
    }
}
