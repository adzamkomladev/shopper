namespace Shopper.Domain.Sales;

/// <summary>The exact amount, then what a customer is likely to hand over: the next whole amount in each note.</summary>
public static class LikelyCash
{
    private static readonly long[] Notes = [5, 10, 20, 50, 100, 200];

    public static IReadOnlyList<long> For(long due) =>
        due <= 0
            ? []
            :
            [
                .. Notes
                    .Select(note => note * Money.Cedi)
                    .Select(note => (due + note - 1) / note * note)
                    .Prepend(due)
                    .Distinct()
                    .Order()
                    .Take(4),
            ];
}
