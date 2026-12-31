using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Domain.Shifts;

namespace Shopper.Desktop.Features.Drawer;

/// <summary>How the figures of a shift read, the same for the totals so far (X) and for a closed shift (Z).</summary>
public abstract class FiguresPage : TillPage
{
    protected void Figures(ZReport z)
    {
        Differences(z.Variances);
        Figures(new ShiftTotals(z.Sales, z.Refunds, z.Tenders, z.OnAccount, z.Cash));
    }

    protected void Figures(ShiftTotals totals)
    {
        using (Row().Gap(16))
        {
            using (Panel("Drawer"))
            {
                Line("Cash at the start", totals.Cash.Float);
                Line("Cash sales", totals.Cash.Sales);
                Line("Cash returns", -totals.Cash.Refunds);
                Line("Paid onto accounts", totals.Account.Payments.Cash);
                Line("Taken out", -totals.Cash.Drops);
                Divider();
                Line("Expected in the drawer", totals.Cash.Expected, strong: true);
            }
            using (Panel("Takings"))
            {
                Line($"Sales ({totals.Sales.Count:N0})", totals.Sales.Gross, strong: true);
                Line("Tax and levies in them", totals.Sales.Tax);
                Line($"Returns ({totals.Refunds.Count:N0})", -totals.Refunds.Total);
                foreach (var tender in totals.Tenders.Where(t => t.Tender != TenderKinds.Cash))
                    Line($"{Look.PaidBy(tender.Tender)} after returns", tender.Expected);
                Line("Sold on account", totals.Account.Sales);
                if (totals.Account.Payments.Momo != 0)
                    Line("MoMo onto accounts", totals.Account.Payments.Momo);
                if (totals.Account.Refunds != 0)
                    Line("Returned to accounts", totals.Account.Refunds);
                if (totals.Account.Points != 0)
                    Line($"Points used ({totals.Account.Points:N0})", totals.Account.PointsValue);
            }
        }
    }

    /// <summary>Said in words, so that short and over never depend on a colour or a minus sign.</summary>
    protected void Differences(List<TenderVariance> variances)
    {
        using (Panel("Counted against expected"))
            foreach (var row in variances)
                using (Row(id: row.Tender).Gap(12).ItemsCenter().MinHeight(28))
                {
                    Text(Look.PaidBy(row.Tender)).Bold().Width(70);
                    Text($"Counted {Money.ToDecimal(row.Declared)}").Share();
                    Text($"Expected {Money.ToDecimal(row.Expected)}").Muted().Share();
                    if (row.Variance == 0)
                        Text("Exact").Bold();
                    else if (row.Variance < 0)
                        Text($"Short {Money.ToDecimal(-row.Variance)}").Bold();
                    else
                        Text($"Over {Money.ToDecimal(row.Variance)}").Bold();
                }
    }

    private Container<Command> Panel(string title)
    {
        var panel = Column(id: title, role: Role.Region, label: title)
            .Share()
            .Pad(20)
            .Gap(8)
            .Fill(Colors.Surface)
            .Radius(8)
            .KeepSize();
        Text(title).Heading().Bold();
        return panel;
    }

    private static string Signed(long amount) => amount == 0 ? "0.00" : Money.ToDecimal(amount);

    private void Line(string name, long amount, bool strong = false)
    {
        using (Row(id: name).Gap(12).ItemsCenter().MinHeight(26))
        {
            var label = Text(name).Grow();
            var value = Text(Signed(amount));
            if (strong)
                (_, _) = (label.Bold(), value.Bold());
        }
    }
}
