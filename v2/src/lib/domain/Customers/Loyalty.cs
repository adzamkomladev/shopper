namespace Shopper.Domain.Customers;

/// <summary>Points are whole numbers. What one is worth is fixed when it is earned.</summary>
public static class Loyalty
{
    /// <summary>The points an amount paid in money earns at a rate, rounded down.</summary>
    public static int Earned(long paid, int rateBps, long pointValue) =>
        paid <= 0 || pointValue <= 0 ? 0 : checked((int)(Money.MulRate(paid, rateBps) / pointValue));

    public static long Worth(int points, long pointValue) => Money.MulRatio(pointValue, points, 1);

    /// <summary>The most points a payment may use: what the customer has, and never more than is left to pay.</summary>
    public static int Usable(int points, long pointValue, long left) =>
        pointValue <= 0 ? 0 : (int)Math.Min(points, left / pointValue);
}

/// <summary>What a customer may spend on account and in points right now.</summary>
public sealed record AccountView(
    long Limit,
    long Balance,
    long Held,
    long Available,
    bool Eligible,
    int Points,
    long PointValue,
    bool LoyaltyEnabled
);
