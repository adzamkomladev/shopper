using Shopper.Domain.Receipts;

namespace Shopper.Application.Reports;

public sealed record StatementPeriod(DateOnly From, DateOnly To);

public sealed record StatementEntry(string Kind, string? Method, long Amount, long Balance, DateTimeOffset OccurredAt);

public sealed record StatementShop(string Name);

public sealed record StatementCustomer(string Name, string Phone);

public sealed record StatementDocument(
    int V,
    StatementShop Shop,
    StatementCustomer Customer,
    StatementPeriod Period,
    long Opening,
    List<StatementEntry> Entries,
    long Closing
)
{
    public byte[] Pdf()
    {
        var paper = new PdfPaper();
        paper.Line(Shop.Name, true);
        paper.Line("ACCOUNT STATEMENT  GHS");
        paper.Line(Customer.Name, true);
        paper.Line($"{Period.From:yyyy-MM-dd} to {Period.To:yyyy-MM-dd}");
        paper.Rule();
        paper.Amount("Opening balance", Opening);
        foreach (var entry in Entries)
        {
            paper.Amount($"{entry.OccurredAt:yyyy-MM-dd}  {entry.Kind} {entry.Method}", entry.Amount);
            paper.Amount("  Balance", entry.Balance);
        }
        paper.Rule();
        paper.Amount("Closing balance", Closing, true);

        return paper.Finish();
    }
}
