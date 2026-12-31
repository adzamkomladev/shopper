using Shopper.Contracts;
using Shopper.Sync;

namespace Shopper.Desktop.Features.Management;

/// <summary>The form's boxes, and the spreadsheet: its rows are checked first, and only what was checked can be imported.</summary>
public sealed partial class DeskForm
{
    /// <summary>The server's own limit. A longer paste is refused whole, never cut short without a word.</summary>
    private const int LongestSheet = 50_000;

    private readonly bool _sheet = action.Fields.Any(f => f.Kind == "spreadsheet");

    /// <summary>What importing these exact rows would do. Any edit or refusal means they are checked again.</summary>
    private DeskResult? _plan;

    private bool Checks => _sheet && _plan is null && _sent is null;

    private string Title =>
        _sheet ? "Import from a spreadsheet"
        : Reviewing && action.Confirm ? $"{action.Label}?"
        : action.Label;

    private string SaveLabel =>
        Busy ? (Checks ? "Checking…" : "Saving…")
        : _sent is not null ? "Send again"
        : Checks ? "Check rows"
        : action.Confirm && !Reviewing ? "Continue"
        : action.Label;

    private string? SaveKey =>
        !_sheet || _sent is not null ? null
        : Checks ? "Ctrl+Enter"
        : "Ctrl+Shift+Enter";

    private void Draw(DeskInput input)
    {
        var field = input.Field;
        var hint =
            input.Elsewhere is { } now ? (now.Length == 0 ? "Somebody else cleared this" : $"Somebody else saved “{now}”")
            : field.Kind == "spreadsheet"
                ? "Paste from Excel or a CSV file, headings first, or type the full path of an .xlsx file (up to 1 MiB). Up to 100 products."
            : field.Kind == "pdf"
                ? "Type the full path of a PDF file on this computer, up to 5 MiB. It is only read when you continue."
            : field.Required ? null
            : "Optional";
        using (Field(field.Label, input.Problem, hint, id: input.Id))
            if (input.Choice is { } choice)
                Select(choice, input.Shown).FillWidth().MinHeight(48);
            else if (input.Date is { } day)
                DateField(day).FillWidth().MinHeight(48);
            else if (input.Time is { } time)
                TimeField(time).FillWidth().MinHeight(48);
            else if (field.Kind == "password")
                PasswordField(input.Text, "").FillWidth().MinHeight(48).FontSize(18).OnKey(Keys.Enter, SaveCommand);
            else if (field.Kind == "spreadsheet")
                // Checking and importing have different keys, so a key held down cannot do both.
                Entry(input.Text, input.Id, "SKU,Name,Selling Price,Tax Class  or  /home/ama/products.xlsx")
                    .Height(220)
                    .FontSize(16)
                    .Wrap(false)
                    .LineNumbers()
                    .OnChange(EditedCommand)
                    .OnKey(Keys.Enter, KeyModifiers.Ctrl, _plan is null ? SaveCommand : null)
                    .OnKey(Keys.Enter, KeyModifiers.Ctrl | KeyModifiers.Shift, _plan is null ? null : SaveCommand);
            else
                Entry(
                        input.Text,
                        input.Id,
                        field.Kind == "money" ? "0.00"
                            : field.Kind == "pdf" ? "/home/ama/certificate.pdf"
                            : null
                    )
                    .OnKey(Keys.Enter, SaveCommand);
    }

    private string? ProblemOf(DeskInput input) =>
        input.Field.Required && string.IsNullOrWhiteSpace(input.Value) ? "This is needed."
        : input.Field.Kind == "spreadsheet" && input.Value.Length > LongestSheet ? "Paste at most 50,000 characters at a time."
        : Attach(input);

    /// <summary>A change to the rows means the check, and the workbook read for it, no longer apply.</summary>
    [Command]
    private void Edited()
    {
        _plan = null;
        foreach (var input in _inputs)
            input.Bytes = null;
    }

    private void Planned()
    {
        if (_plan is { } plan)
            Banner(NoticeKind.Info, $"{plan.Message} Nothing is saved until you import.", id: "desk-plan");
    }

    /// <summary>The products moved on after the check, so what was agreed to is no longer what would happen.</summary>
    private void Outdated()
    {
        if (_sheet && _sent is null && Refusal is ServerRefused { Code: "CONFLICT" })
            Problem = "Products changed after these rows were checked. Your rows are kept. Check them again.";
    }
}
