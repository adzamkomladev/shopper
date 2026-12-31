namespace Shopper.Domain.Shifts;

/// <summary>Raw browser form, before the count is checked and totalled.</summary>
public sealed record DrawerTally(Dictionary<string, int> Counts, long Card, long Momo)
{
    public DrawerCount Declare() => DrawerCount.Of(Counts, Card, Momo, "AMOUNT_INVALID");
}
