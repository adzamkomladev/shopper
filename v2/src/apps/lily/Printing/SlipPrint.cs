using Shopper.Desktop.Customers;
using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Printing;

internal sealed record SlipNames(string Shop, string Register, string Cashier);

/// <summary>The small papers: money onto an account, and the page that proves a printer works.</summary>
internal static class SlipPrint
{
    /// <summary>What they now owe is not on it: with the server away, the till cannot know.</summary>
    public static byte[] Account(AccountSlip slip, SlipNames names, string model, int paperMm)
    {
        var paper = new EscPos(PrinterModel.Named(model), paperMm).Start();
        if (slip.Method == TenderKinds.Cash)
            paper.OpenDrawer();
        paper.Centre().Bold(true).Fit(names.Shop);
        paper.Double(true).Line("ACCOUNT PAYMENT").Double(false).Bold(false).Fit(names.Register);
        paper.Left().Rule().Row("Date", Accra.Clock(slip.At)[..16]).Row("Cashier", names.Cashier);
        paper.Fit($"Customer {slip.Customer}").Rule();
        paper.Bold(true).Row(ReceiptPrint.Way(slip.Method), ReceiptPrint.Ghs(slip.Amount)).Bold(false);
        if (slip.Reference is { } reference)
            paper.Fit($"  Ref {reference}");
        return paper.Feed(1).Centre().Line("Thank you").CutPaper();
    }

    public static byte[] Test(string model, int paperMm, string connection)
    {
        var paper = new EscPos(PrinterModel.Named(model), paperMm);
        paper.Start().Centre().Bold(true).Line("Printer test").Bold(false).Line($"Model: {model}");
        return paper.Line($"Paper: {paperMm} mm ({paper.Columns} columns)").Line(connection).CutPaper();
    }

    public static byte[] Drawer(string model) => new EscPos(PrinterModel.Named(model), 80).Start().OpenDrawer().Bytes();
}
