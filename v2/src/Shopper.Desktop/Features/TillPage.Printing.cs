using Shopper.Desktop.Printing;
using Shopper.Desktop.Selling;
using Shopper.Domain.Receipts;

namespace Shopper.Desktop.Features;

/// <summary>What became of a receipt's paper, and a way to get another.</summary>
public abstract partial class TillPage
{
    /// <summary>Whether this till has a printer, as of the last look.</summary>
    protected bool HasPrinter { get; private set; }

    protected async Task LookForPrinterAsync(Till till) =>
        HasPrinter = (await till.Settings.ReadAsync()).Value.Printer is not null;

    /// <param name="last">The till's latest paper, which may be another sale's.</param>
    /// <param name="printed">Whether a copy came out before.</param>
    /// <param name="retry">Primary where there is nothing better to do than print it again.</param>
    /// <returns>Whether the paper is still owed: printing again is then the thing to do.</returns>
    protected bool Copies(PrintJob? last, ReceiptDocument paper, bool printed, Command print, ButtonKind retry)
    {
        var what = paper.Kind == "refund" ? "credit note" : "receipt";
        var job = last?.Paper == paper.Header.ReceiptNumber ? last : null;
        var failed = job?.Outcome == PrintOutcome.Failed;
        if (failed)
            Banner(NoticeKind.Warning, $"The {what} did not print. {job!.Problem}", id: "paper");
        var printing = job?.Outcome == PrintOutcome.Printing;
        printed |= job?.Outcome == PrintOutcome.Printed;
        Button(
                printing ? "Printing…"
                    : failed ? "Retry printing · Alt+R"
                    : printed ? "Print another copy"
                    : paper.Kind == "refund" ? "Print the credit note"
                    : "Print the receipt",
                print,
                failed ? retry : ButtonKind.Standard,
                id: "print"
            )
            .FillWidth()
            .MinHeight(52)
            .Tooltip("Alt+R")
            .Disabled(printing);
        return failed;
    }

    /// <summary>A printer's refusal is shown by <see cref="Copies"/>, beside the paper it is about.</summary>
    protected async Task CopyAsync(Till till, Cashier cashier, ReceiptDocument paper)
    {
        await TryAsync(() => till.Printing.CopyAsync(cashier, paper));
        if (ProblemCode?.StartsWith("PRINTER_", StringComparison.Ordinal) == true)
            Problem = null;
        Invalidate();
    }
}
