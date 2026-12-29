using System.Globalization;
using Shopper.Domain;
using Shopper.Domain.Shifts;

namespace Shopper.Desktop.Features.Drawer;

/// <summary>The blind count: pieces of each note and coin, then what each machine printed.</summary>
public sealed partial class DrawerPage
{
    private const int Across = 5;

    private static readonly string[] Machines = ["Card machine total", "MoMo total"];

    // One box for each face, then the two machines. What was typed stays while the person looks at another screen.
    private readonly TextEditor[] _typed =
    [
        .. DrawerCount.Faces.Select(_ => new TextEditor { MaxLength = 6, Filter = TextFilter.Number }),
        .. Machines.Select(_ => new TextEditor { MaxLength = 12 }),
    ];
    private bool _counting;
    private bool _finishing;
    private int? _wrong;

    private static string FieldOf(int box) => $"count-{box}";

    private static string NameOf(int box) =>
        box >= DrawerCount.Faces.Length ? Machines[box - DrawerCount.Faces.Length]
        : DrawerCount.Faces[box] >= Money.Cedi ? $"GH₵ {DrawerCount.Faces[box] / Money.Cedi}"
        : $"{DrawerCount.Faces[box] / Money.Pesewa}p";

    private int? Pieces(int box) =>
        _typed[box].Length == 0 ? 0
        : int.TryParse(_typed[box].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
        && n <= DrawerCount.MostPieces
            ? n
        : null;

    private void Counting()
    {
        if (!_finishing)
            Shortcut(Keys.F5, FinishCommand);
        var cash = DrawerCount.Faces.Select((face, box) => (long)face * (Pieces(box) ?? 0)).Sum();
        using (Column().Grow().MinHeight(0).ScrollY().Pad(24).Gap(14))
        {
            Text(
                    "Type how many of each there are. Leave a box empty for zero. Use a minus if a machine refunded more than it took."
                )
                .Muted()
                .Wrap();
            foreach (var row in Enumerable.Range(0, _typed.Length).Chunk(Across))
                using (Row(id: row[0]).Gap(12).KeepSize())
                    foreach (var box in row)
                        using (Column(id: box).Share().MinWidth(0))
                        using (Field(NameOf(box), _wrong == box ? Problem : null, id: FieldOf(box)))
                            Entry(_typed[box], FieldOf(box), box < DrawerCount.Faces.Length ? "0" : "0.00")
                                .OnChange(RecountCommand)
                                .OnKey(Keys.Enter, NextCommand(box));
            if (_wrong is null)
                ProblemBanner();
        }
        Divider();
        using (Row().Pad(20).Gap(16).ItemsCenter().KeepSize().Fill(Colors.Surface))
        {
            Text($"{Money.Format(cash)} counted").FontSize(22).Bold();
            Spacer();
            Button("Back", BackCommand).MinHeight(56);
            Button("Finish the count", FinishCommand, ButtonKind.Primary).MinHeight(56).Tooltip("F5").Disabled(Busy);
        }
        if (_finishing)
            using (Dialog().Width(480).Pad(24).Gap(16).OnDismiss(NotYetCommand))
            {
                DialogTitle("Is the count finished?");
                Text(
                        $"{Money.Format(cash)} in the drawer. The count cannot be changed, and this till stops selling until the shift is closed."
                    )
                    .Wrap();
                using (Row().Gap(12))
                {
                    Spacer();
                    Button("Keep counting", NotYetCommand).MinHeight(48);
                    Button("Yes, it is finished", DeclareCommand, ButtonKind.Primary).MinHeight(48).Disabled(Busy);
                }
            }
    }

    [Command]
    private void Recount() => (_wrong, Problem) = (null, null);

    [Command]
    private void StartCount()
    {
        (_counting, _wrong, Problem) = (true, null, null);
        FocusFirst();
    }

    [Command]
    private void Back()
    {
        (_counting, _wrong, Problem) = (false, null, null);
        Refresh();
    }

    [Command]
    private void NotYet()
    {
        _finishing = false;
        FocusFirst();
    }

    [Command]
    private void Next(int box)
    {
        if (box + 1 < _typed.Length)
            Focus(FieldOf(box + 1));
        else
            Finish();
    }

    [Command]
    private void Finish()
    {
        if (Read() is not null)
            _finishing = true;
    }

    /// <returns>Null when a box holds something that cannot be right, which is then said beside it.</returns>
    private DrawerCount? Read()
    {
        (_wrong, Problem) = (null, null);
        var counts = new Dictionary<string, int>();
        foreach (var (box, face) in DrawerCount.Faces.Index())
            if (Pieces(box) is not { } pieces)
                return Wrong(box, "Type a whole number.");
            else if (pieces > 0)
                counts[face.ToString(CultureInfo.InvariantCulture)] = pieces;
        var machines = new long[Machines.Length];
        foreach (var i in Enumerable.Range(0, machines.Length))
        {
            var box = DrawerCount.Faces.Length + i;
            if (_typed[box].Value.Trim().Length > 0 && !DrawerCount.TryTerminal(_typed[box].Value, out machines[i]))
                return Wrong(box, "Use whole pesewas, like -12.50.");
        }
        return DrawerCount.Of(counts, machines[0], machines[1]);
    }

    private DrawerCount? Wrong(int box, string why)
    {
        (_wrong, Problem) = (box, why);
        Focus(FieldOf(box));
        return null;
    }

    [Command]
    private async void Declare()
    {
        if (Read() is not { } count)
        {
            _finishing = false;
            return;
        }
        var done = await OnceAsync(() => till.Shifts.CountAsync(cashier, count));
        _finishing = false;
        if (done)
        {
            (_counting, _shift) = (false, null);
            foreach (var box in _typed)
                box.SetText("");
            await ReadAsync();
        }
        FocusFirst();
        Invalidate();
    }
}
