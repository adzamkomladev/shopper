namespace Shopper.Domain.Customers;

/// <summary>A line of the credit ledger: a debt is positive, a payment negative.</summary>
public sealed record CreditLine(string Kind, long Amount, DateTimeOffset At, string? Reason = null)
{
    public const string Interest = "interest";
    public const string CarriedInterest = "Interest carried over";

    public bool IsPrincipal => Kind != Interest && !(Kind == "transfer" && Reason == CarriedInterest);
}

/// <summary>A line of the points ledger. An expiry names the lot it lapses.</summary>
public sealed record PointsLine(Guid Id, string Reason, int Points, DateTimeOffset At, Guid? LotId);

/// <summary>Points earned at one moment, and how many of them are still unspent.</summary>
public sealed record PointsLot(Guid Id, DateTimeOffset At, int Left);

/// <summary>The rules by which an account changes with time alone: when interest falls due and when points lapse.</summary>
public static class AccountDates
{
    /// <summary>Spending takes the oldest points first. Points that came any other way than by earning never lapse.</summary>
    public static IReadOnlyList<PointsLot> Lots(IReadOnlyCollection<PointsLine> lines)
    {
        var expired = lines
            .Where(l => l is { Reason: "expire", LotId: not null })
            .GroupBy(l => l.LotId!.Value)
            .ToDictionary(g => g.Key, g => -g.Sum(l => l.Points));
        var spent = Math.Max(0, -lines.Where(l => l.Reason is not ("earn" or "expire")).Sum(l => l.Points));
        var lots = new List<PointsLot>();
        foreach (var lot in lines.Where(l => l.Reason == "earn").OrderBy(l => l.At).ThenBy(l => l.Id))
        {
            var capacity = lot.Points - expired.GetValueOrDefault(lot.Id);
            var used = Math.Min(capacity, spent);
            spent -= used;
            // A lot lapses once. Points a refund gives back to it afterwards stay the customer's.
            lots.Add(new PointsLot(lot.Id, lot.At, expired.ContainsKey(lot.Id) ? 0 : capacity - used));
        }
        return lots;
    }

    /// <summary>
    /// The lots that still hold points to lapse. Points a refund gives back after a lot's day come too late to lapse with it.
    /// </summary>
    public static IEnumerable<PointsLot> LiveLots(IReadOnlyCollection<PointsLine> lines, int expiryDays)
    {
        var givenBack = lines.Where(l => l is { Reason: "reverse", Points: > 0 }).Select(l => l.At).DefaultIfEmpty().Max();
        return Lots(lines).Select(AsOfItsDay).Where(l => l.Left > 0);

        PointsLot AsOfItsDay(PointsLot lot)
        {
            var day = lot.At.AddDays(expiryDays);
            return lot.Left == 0 || givenBack <= day
                ? lot
                : lot with
                {
                    Left = Math.Min(lot.Left, Lots([.. lines.Where(l => l.At <= day)]).Single(l => l.Id == lot.Id).Left),
                };
        }
    }

    /// <summary>
    /// What is past its terms: each payment settles the oldest debt first, and a debt is late from the day after its terms
    /// end. Interest itself never earns interest.
    /// </summary>
    public static long Overdue(IReadOnlyCollection<CreditLine> lines, int termsDays, DateTimeOffset at)
    {
        var principal = lines.Where(l => l.IsPrincipal && l.At <= at).OrderBy(l => l.At).ToList();
        var credit = -Money.Sum(principal.Where(l => l.Amount < 0).Select(l => l.Amount));
        var overdue = 0L;
        foreach (var debt in principal.Where(l => l.Amount > 0))
        {
            var settled = Math.Min(debt.Amount, credit);
            credit -= settled;
            if (Accra.Day(at).DayNumber - Accra.Day(debt.At).DayNumber > termsDays)
                overdue = Money.Add(overdue, debt.Amount - settled);
        }
        return overdue;
    }

    /// <summary>
    /// The first of the oldest month with something overdue and no interest charged yet, so a box that was off for months
    /// catches up month by month. Null when nothing will fall due as things stand.
    /// </summary>
    public static DateTimeOffset? NextInterest(IReadOnlyCollection<CreditLine> lines, int termsDays)
    {
        if (lines.Count == 0)
            return null;
        var charged = lines.Where(l => l.Kind == CreditLine.Interest).ToList();
        var from = charged.Count > 0 ? charged.Max(l => l.At) : lines.Min(l => l.At);
        // Past the last entry's terms and the month after them, nothing new can become overdue.
        var horizon = lines.Max(l => l.At).AddDays(termsDays + 62);
        for (var month = MonthAfter(from); month <= horizon; month = MonthAfter(month))
            if (Overdue(lines, termsDays, month) > 0)
                return month;
        return null;
    }

    private static DateTimeOffset MonthAfter(DateTimeOffset at) =>
        new DateTimeOffset(at.UtcDateTime.Year, at.UtcDateTime.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);
}
