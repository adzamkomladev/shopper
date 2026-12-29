using System.Globalization;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Domain;

namespace Shopper.Desktop.Features.Settings;

/// <summary>How this till is set up: its printer, the names on its receipts, and when a return needs a manager.</summary>
public sealed partial class SettingsPage(Till till, Cashier cashier, Action<string> say) : TillPage
{
    /// <summary>The box each refusal belongs to.</summary>
    private static readonly Dictionary<string, string> Boxes = new()
    {
        ["SETTINGS_HOST"] = "host",
        ["SETTINGS_PORT"] = "port",
        ["SETTINGS_NAME"] = "usb",
        ["SETTINGS_PATH"] = "path",
        ["SETTINGS_STORE"] = "store",
        ["SETTINGS_REGISTER"] = "register",
        ["SETTINGS_DAYS"] = "days",
        ["SETTINGS_VARIANCE"] = "variance",
        ["SETTINGS_SCANNER"] = "scanner",
        ["SETTINGS_DISPLAY"] = "display",
        ["SETTINGS_SCALE"] = "scale",
    };

    private readonly TextEditor _store = new() { MaxLength = 100 };
    private readonly TextEditor _register = new() { MaxLength = 100 };
    private readonly TextEditor _days = new() { MaxLength = 3, Filter = TextFilter.Number };
    private readonly TextEditor _variance = new() { MaxLength = 12 };
    private SavedSettings? _saved;
    private bool _pinForReturns;

    /// <summary>Shows what is saved. What somebody is still changing is kept while they look at another screen.</summary>
    public async void Refresh()
    {
        SavedSettings? now = null;
        await TryAsync(async () => now = await till.Settings.ReadAsync());
        if (now is not null && now.Revision != _saved?.Revision)
            Fill(now);
        Invalidate();
        await FindAsync();
        Invalidate();
    }

    private void Fill(SavedSettings saved)
    {
        _saved = saved;
        var value = saved.Value;
        _store.SetText(value.StoreName ?? till.Register.BranchName);
        _register.SetText(value.RegisterName ?? till.Register.RegisterName);
        _days.SetText(value.ReturnWindowDays.ToString(CultureInfo.InvariantCulture));
        _pinForReturns = value.RequirePinForReturns;
        _variance.SetText(Money.ToInput(value.VarianceThreshold));
        FillPrinter(value);
        FillDevices(value);
    }

    protected override void Render()
    {
        Shortcut(Keys.F5, SaveCommand);
        using (Content("Settings", id: "settings").Focusable())
        {
            if (_saved is null)
                return;
            using (Column().Grow().MinHeight(0).ScrollY().PadX(24).PadY(10))
            using (Row().FillWidth().MaxWidth(1100).Gap(20).ItemsStart())
            {
                using (Column().Share().Gap(20))
                {
                    using (Card("Receipts"))
                        Printing();
                    using (Card("Scanner, scale and customer screen"))
                        Plugged();
                }
                using (Column().Share().Gap(20))
                {
                    using (Card("Names on the receipt"))
                    {
                        Named("Shop", _store, "store", "SETTINGS_STORE");
                        Named("This till", _register, "register", "SETTINGS_REGISTER");
                    }
                    using (Card("Returns and shifts"))
                    {
                        Returning();
                        using (
                            Field(
                                "Shift difference allowed, GH₵",
                                At("SETTINGS_VARIANCE"),
                                "Larger cash, card or MoMo differences need a manager.",
                                id: "variance"
                            )
                        )
                            Entry(_variance, "variance").OnKey(Keys.Enter, SaveCommand);
                    }
                }
            }
            Divider();
            using (Row().Pad(16).PadX(24).Gap(16).ItemsCenter().Fill(Colors.Surface).KeepSize())
            {
                using (Column().Grow())
                    if (Unreached is null && (ProblemCode is null || !Boxes.ContainsKey(ProblemCode)))
                        ProblemBanner();
                Button(Busy ? "Saving…" : "Save changes · F5", SaveCommand, ButtonKind.Primary)
                    .MinWidth(200)
                    .MinHeight(52)
                    .Tooltip("F5")
                    .Disabled(Busy);
            }
        }
    }

    private Container<Command> Card(string title)
    {
        var card = Column(role: Role.Group, label: title)
            .FillWidth()
            .Pad(16)
            .Gap(12)
            .Fill(Colors.Surface)
            .Border(1, Colors.Border)
            .Radius(8);
        Text(title).Heading().Bold();
        return card;
    }

    private void Named(string label, TextEditor editor, string id, string code)
    {
        using (Field(label, At(code), id: id))
            Entry(editor, id).OnKey(Keys.Enter, SaveCommand);
    }

    private void Returning()
    {
        Switch("A manager approves every return", _pinForReturns, AskManagerCommand).MinHeight(44).ItemsCenter();
        using (
            Field(
                "Days without manager approval",
                At("SETTINGS_DAYS"),
                _pinForReturns ? null : "After that a manager types their PIN",
                id: "days"
            )
        )
            Entry(_days, "days", "30").Disabled(_pinForReturns).OnKey(Keys.Enter, SaveCommand);
    }

    /// <summary>The refusal, when it is about this box.</summary>
    private string? At(string code) => ProblemCode == code ? Problem : null;

    [Command]
    private void AskManager() => _pinForReturns = !_pinForReturns;

    [Command]
    private async void Save()
    {
        if (_saved is not { } saved)
            return;
        var next = saved.Value with
        {
            StoreName = _store.Value.Trim(),
            RegisterName = _register.Value.Trim(),
            RequirePinForReturns = _pinForReturns,
            ReturnWindowDays = int.TryParse(_days.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var days)
                ? days
                : -1,
            VarianceThreshold = Money.TryParse(_variance.Value, out var threshold) ? threshold : -1,
            PrintAutomatically = _automatic,
            PaperMm = _paperMm,
            Printer = Chosen,
            Scanner = _scanner.Chosen,
            Scale = _scale.Chosen,
            Display = _display.Chosen,
            CustomerScreen = _customerScreen,
        };
        if (!await OnceAsync(() => till.Settings.SaveAsync(cashier, next, saved.Revision)))
        {
            GoToProblem();
            return;
        }
        await till.Devices.ApplyAsync(next);
        Refresh();
        say("Settings saved");
    }

    private void GoToProblem()
    {
        if (Unreached is not null)
            ToWhere();
        else if (ProblemCode is { } code && Boxes.TryGetValue(code, out var box))
            Focus(box);
        Invalidate();
    }
}
