using System.Globalization;
using Shopper.Contracts;

namespace Shopper.Desktop.Features.Management;

/// <summary>One box of a management form: the control's state, and the exact text the server is sent for it.</summary>
internal sealed class DeskInput
{
    private readonly DeskOption[] _options = [];

    public DeskInput(DeskField field)
    {
        Field = field;
        Id = "desk-" + field.Key;
        Text = new TextEditor { KeepsUndo = field.Kind != "password", Multiline = field.Kind == "spreadsheet" };
        Text.SetText(field.Value);
        if (field.Kind == "choice")
        {
            _options = Options(field);
            Shown = [.. _options.Select(o => new SelectOption(o.Label))];
            Choice = new SelectState(Array.FindIndex(_options, o => o.Value == field.Value));
        }
        else if (field.Kind == "date")
            Date = new DateState(DateOf(field.Value));
        else if (field.Kind == "time")
            Time = new TimeState(TimeOf(field.Value));
    }

    /// <summary>What the server last said about this box, its current value included.</summary>
    public DeskField Field { get; private set; }
    public string Id { get; }
    public TextEditor Text { get; }
    public SelectOption[] Shown { get; } = [];
    public SelectState? Choice { get; }
    public DateState? Date { get; }
    public TimeState? Time { get; }
    public string? Problem { get; set; }

    /// <summary>What somebody else saved here while this box was being changed.</summary>
    public string? Elsewhere { get; private set; }

    /// <summary>The file this box names, as it was when the form last read it. What is sent is what was looked at.</summary>
    public byte[]? Bytes { get; set; }

    /// <summary>A PDF's hash and the id the server gave it. A retry of the same file does not upload it again.</summary>
    public (string Hash, string Id)? Uploaded { get; set; }

    public string Value
    {
        get
        {
            if (Choice is { } choice)
                return _options[choice.Selected].Value;
            // An untouched date or time goes back exactly as it came.
            if (Date is { } day)
                return day.Date == DateOf(Field.Value)
                    ? Field.Value
                    : day.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
            if (Time is { } time)
                return time.Time == TimeOf(Field.Value)
                    ? Field.Value
                    : time.Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
            return Text.Value;
        }
    }

    public bool Dirty => Value != Field.Value;

    /// <summary>The value in words, for the question asked before it is sent.</summary>
    public string Words => Value.Length == 0 ? "None" : Label(Value);

    /// <summary>The record changed on the server. What was typed stays; a box nobody touched takes the new value.</summary>
    public DeskInput Renewed(DeskField fresh)
    {
        if (!Dirty)
            return new DeskInput(fresh);
        if (fresh.Value != Field.Value)
            Elsewhere = Label(fresh.Value);
        Field = fresh;
        return this;
    }

    /// <summary>A PIN or password is never shown, not even how long it is.</summary>
    private string Label(string value) =>
        Field.Kind == "password" && value.Length > 0 ? "Hidden" : _options.FirstOrDefault(o => o.Value == value)?.Label ?? value;

    /// <summary>The list always holds the value it starts on, so nothing is chosen that nobody chose.</summary>
    private static DeskOption[] Options(DeskField field)
    {
        var options = field.Options ?? [];
        if (!field.Required && options.All(o => o.Value.Length > 0))
            options = [new DeskOption("", "None"), .. options];
        return options.Any(o => o.Value == field.Value)
            ? options
            : [new DeskOption(field.Value, field.Value.Length == 0 ? "Choose one" : field.Value), .. options];
    }

    private static DateOnly? DateOf(string value) =>
        DateOnly.TryParse(value, CultureInfo.InvariantCulture, out var day) ? day : null;

    private static TimeOnly? TimeOf(string value) =>
        TimeOnly.TryParse(value, CultureInfo.InvariantCulture, out var time) ? time : null;
}
