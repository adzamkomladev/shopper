using Shopper.Domain;

namespace Shopper.Tests.Rules;

public sealed class MoneyTests
{
    [Theory]
    [InlineData("12.50", 125_000L)]
    [InlineData("1,250.00", 12_500_000L)]
    [InlineData("1,234,567.5", 12_345_675_000L)]
    [InlineData("12,50", null)]
    [InlineData("1,2", null)]
    [InlineData(",500", null)]
    [InlineData("1250,000", null)]
    public void A_comma_never_makes_an_amount_larger_than_what_was_meant(string typed, long? amount) =>
        Assert.Equal(amount, Money.TryParse(typed, out var read) ? read : null);
}
