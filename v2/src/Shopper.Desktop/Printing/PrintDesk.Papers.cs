using System.Text.Json.Nodes;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Receipts;

namespace Shopper.Desktop.Printing;

/// <summary>One paper: sent, told of, and written down beside its sale.</summary>
public sealed partial class PrintDesk
{
    private async Task PaperAsync(
        Cashier cashier,
        ReceiptDocument receipt,
        Printer printer,
        int paperMm,
        bool reprint,
        bool openDrawer
    )
    {
        // The one who sold it, even if they have signed out by the time it prints.
        var actor = cashier.Actor(clock.Read().Device);
        var bytes = ReceiptPrint.Encode(receipt, printer.Model, paperMm, reprint, openDrawer);
        Func<string?, Task>? record =
            receipt.Kind == "refund" ? null : problem => RecordAsync(actor, receipt.SaleId, reprint, problem);
        await SendAsync(receipt.Header.ReceiptNumber, printer, bytes, record);
    }

    /// <param name="quiet">For what is no receipt: it is only spoken of when it fails.</param>
    private async Task SendAsync(
        string? paper,
        Printer printer,
        byte[] bytes,
        Func<string?, Task>? record = null,
        bool quiet = false
    )
    {
        if (!quiet)
            Say(new(paper, PrintOutcome.Printing));
        try
        {
            await PrinterLink.SendAsync(printer.Connection, bytes);
        }
        catch (PrinterFault fault)
        {
            var what =
                paper is not null ? ""
                : quiet ? "The drawer did not open. "
                : "The slip did not print. ";
            Say(new(paper, PrintOutcome.Failed, what + fault.Message));
            await (record?.Invoke(fault.Message) ?? Task.CompletedTask);
            throw Refusal(fault);
        }
        if (!quiet)
            Say(new(paper, PrintOutcome.Printed));
        await (record?.Invoke(null) ?? Task.CompletedTask);
    }

    /// <summary>One paper at a time, records included, so two never mix and a second copy knows about the first.</summary>
    private async Task TurnAsync(Func<Task> print)
    {
        await _turn.WaitAsync();
        try
        {
            await print();
        }
        finally
        {
            _turn.Release();
        }
    }

    private static RuleException Refusal(PrinterFault fault) =>
        new(fault.MaybePrinted ? "PRINTER_UNCERTAIN" : "PRINTER_OFFLINE", fault.Message);

    private void Say(PrintJob job)
    {
        Last = job;
        Changed?.Invoke();
    }

    private Task<int> RecordAsync(LocalActor actor, Guid saleId, bool reprint, string? problem) => commands.RunAsync(actor, db =>
        {
            DateTimeOffset? printed = problem is null ? clock.Read().Device : null;
            var copies = reprint && problem is null ? 1 : 0;
            var changed = db.Execute(
                $"""
                UPDATE receipt_output SET print_error = {problem}, printed_at = coalesce(printed_at, {printed}),
                  reprints = reprints + {copies}
                WHERE sale_id = {saleId}
                """
            );
            var audit = new JsonObject { ["saleId"] = saleId.ToString() };
            if (problem is not null)
                audit["error"] = problem;
            var command =
                problem is not null ? "receipt.print.failed"
                : reprint ? "receipt.reprint"
                : "receipt.print";
            return (changed, command, new LocalAudit(audit, "sale", saleId));
        });
}
