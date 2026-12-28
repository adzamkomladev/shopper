using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Domain.Refunds;

namespace Shopper.Desktop.Features.Sales;

/// <summary>A return that was sent, whose answer never came. It is asked about again as it was, before anything else.</summary>
public sealed partial class ReturnPage
{
    private void Unanswered(RefundSnapshot waiting)
    {
        using (Column().Grow().MinHeight(0).ScrollY().Pad(20).Gap(14))
        {
            Text("Do not pay yet").FontSize(26).Bold();
            Text("This return was sent to the shop’s server, and no answer came. It may or may not have gone through.").Wrap();
            using (Column().Gap(0))
            {
                Text($"Waiting to give back by {Look.PaidBy(waiting.Tender.Kind)}").Muted();
                Amount(waiting.Total, 28, "Waiting to give back");
            }
            foreach (var line in waiting.Lines)
                Text($"{Amount(line.Tax.QuantityThousandths, line.BaseUnit)} × {line.Name}").Id(line.Id).Wrap();
            Text(waiting.Reason).Small().Muted().Wrap();
        }
        using (Column().Pad(20).PadTop(8).Gap(12).KeepSize())
        {
            ProblemBanner();
            Button(Busy ? "Asking…" : "Ask the server again", AgainCommand, ButtonKind.Primary, id: "again")
                .FillWidth()
                .MinHeight(60)
                .FontSize(18)
                .Tooltip("F5")
                .Disabled(Busy);
        }
    }

    [Command]
    private async void Again()
    {
        ReceiptDocument? note = null;
        if (await OnceAsync(async () => note = await till.Returns.ResumeAsync(cashier, found)))
            Finish(note!);
        else if (ProblemCode != "REFUND_UNANSWERED")
            await ReadAgainAsync();
    }

    /// <summary>Refused for good, and nothing was paid. Shows what is left to return, with the reason still on screen.</summary>
    private async Task ReadAgainAsync()
    {
        var why = Problem;
        await TryAsync(async () => found = await till.Returns.FindAsync(Sold.Sale.ReceiptNumber!));
        _taking.Clear();
        await PreviewAsync();
        Problem = why;
    }
}
