using System.Text.RegularExpressions;

namespace Shopper.Domain.Sales;

/// <summary>What must be true of an uploaded sale before any of it is compared with the shop's records.</summary>
internal static partial class SaleShape
{
    private static readonly string[] Units = ["each", "kg", "g", "l", "ml"];

    [GeneratedRegex("^[a-zA-Z0-9]{4,12}$")]
    private static partial Regex ApprovalCode();

    [GeneratedRegex("^[0-9]{4}$")]
    private static partial Regex LastFour();

    public static bool IsValid(SaleSnapshot sale) =>
        sale is { AppVersion.Length: > 0, Lines.Count: > 0, Tenders.Count: > 0, Total: >= 0, Paid: >= 0, Change: >= 0 }
        && (sale.ReceiptNumber is null || ReceiptNumber.IsValid(sale.ReceiptNumber))
        && sale.Lines.All(IsValid)
        && sale.Tenders.All(IsValid)
        && sale.Customer is null or { IsReadable: true }
        && OncePerAccount(sale);

    /// <summary>One hold settles one payment, so a sale has at most one on account and one in points, and a customer for them.</summary>
    private static bool OncePerAccount(SaleSnapshot sale)
    {
        var kinds = sale.Tenders.Select(t => t.Kind).Where(k => k is TenderKinds.Credit or TenderKinds.Loyalty).ToList();
        return kinds.Distinct().Count() == kinds.Count && (kinds.Count == 0 || sale.Customer is not null);
    }

    private static bool IsValid(SaleLine? line) =>
        line is not null
        && Units.Contains(line.BaseUnit)
        && line is { Discount: >= 0, Tax: { UnitPrice: >= 0, QuantityThousandths: > 0 } }
        && (
            line.Override is null
            || (line.Override is { ListPrice: >= 0, Reason.Length: <= 500 } && line.Override.Reason.Trim() != "")
        )
        && line.Label is null or { Kind: LabelKinds.Weight } or { Kind: LabelKinds.Price, OriginalPriceId: not null };

    public static bool IsValid(SaleTender? tender) =>
        tender?.Kind switch
        {
            TenderKinds.Cash => tender.Amount >= 0,
            TenderKinds.Card => tender.Amount > 0
                && ApprovalCode().IsMatch(tender.ApprovalCode ?? "")
                && (tender.Last4 is null || LastFour().IsMatch(tender.Last4)),
            TenderKinds.Momo => tender is { Amount: > 0, Reference: not null },
            TenderKinds.Credit => tender.Amount > 0,
            TenderKinds.Loyalty => tender is { Amount: > 0, Points: > 0 },
            _ => false,
        };
}
