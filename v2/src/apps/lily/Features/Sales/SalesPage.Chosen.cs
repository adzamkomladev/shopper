using Shopper.Desktop.Returns;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;

namespace Shopper.Desktop.Features.Sales;

/// <summary>The sale that was picked: its paper, a copy of it, and the way to take its goods back.</summary>
public sealed partial class SalesPage
{
    /// <summary>Whether a copy of the chosen sale's receipt ever came out of the printer.</summary>
    private bool _printed;

    private void Chosen()
    {
        if (_shown is not { } paper || _found is not { } found)
        {
            using (Column().Pad(24).Gap(6))
            {
                Text("Choose a sale").Heading().Bold();
                Text("Its receipt shows here.").Muted();
            }
            return;
        }
        var note = paper.Kind == "refund";
        if (note)
            using (Column().Pad(20).PadBottom(0).Gap(2).KeepSize())
            {
                Text(GiveBack(paper)).Lead().Bold();
                Amount(paper.Total, 38, "Give back");
            }
        using (Column().Grow().MinHeight(0).ScrollY().Pad(16).ItemsCenter().Fill(Colors.Background))
            Paper(paper);
        using (Column().Pad(16).Gap(8).KeepSize())
        {
            Text(paper.Header.ReceiptNumber ?? "No number yet").Bold().Ellipsis();
            // Another till's sale has its paper record there.
            var unprinted =
                HasPrinter
                && (found.Here || note)
                && Copies(till.Printing.Last, paper, printed: note || _printed, PrintCommand, ButtonKind.Primary);
            if (note || !cashier.May(Permissions.RequestRefund))
                return;
            var any = Returnable(found);
            if (!any)
                Text("Everything that may come back has come back.").Small().Muted();
            Button(
                    found.Unanswered is null ? "Return goods" : "Finish the return",
                    ReturnCommand,
                    unprinted ? ButtonKind.Standard : ButtonKind.Primary
                )
                .FillWidth()
                .MinHeight(52)
                .Tooltip("Alt+E")
                .Disabled(!any || Busy);
        }
    }

    private bool Returnable(FoundSale found) =>
        cashier.May(Permissions.RequestRefund)
        && (found.Unanswered is not null || found.Sold.Sale.Lines.Any(found.Sold.Returnable));

    private static string GiveBack(ReceiptDocument note) =>
        note.Total == 0 ? "Nothing to hand over"
        : note.Tenders.Any(t => t.Kind == "cash") ? "Give back in cash"
        : note.Tenders.Any(t => t.Kind == "momo") ? "MoMo refund recorded. Check wallet status."
        : "Refunded on the card machine";

    /// <summary>Whether this paper is on screen, with what became of it beside it.</summary>
    public bool Shows(string paper) => _returning is null && _shown?.Header.ReceiptNumber == paper;

    private async void LookForPaper()
    {
        _printed = false;
        if (_found is not { Here: true } found)
            return;
        var printed = await till.Printing.PrintedAsync(found.Sold.Sale.Id);
        if (_found == found)
            _printed = printed;
        Invalidate();
    }

    [Command]
    private async void Print()
    {
        if (HasPrinter && _returning is null && _shown is { } paper && (paper.Kind == "refund" || _found is { Here: true }))
            await CopyAsync(till, cashier, paper);
    }
}
