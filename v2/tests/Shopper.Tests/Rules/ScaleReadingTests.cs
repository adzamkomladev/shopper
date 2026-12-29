using Shopper.Desktop.Devices;

namespace Shopper.Tests.Rules;

/// <summary>What a scale says, and which of it may be charged for.</summary>
public sealed class ScaleReadingTests
{
    [Theory]
    [InlineData("ST,GS,+0001.234kg", 1_234)]
    [InlineData("ST,NT,+  0.750 kg", 750)]
    [InlineData("ST,+00250.5  g", 251)]
    [InlineData("ST,GS,  12.5 KG", 12_500)]
    public void A_steady_weight_is_read_in_kilograms_to_the_gram(string line, long thousandths) =>
        Assert.Equal((ScaleState.Steady, thousandths), (ScaleReading.Parse(line)!.State, ScaleReading.Parse(line)!.In("kg")));

    [Fact]
    public void Goods_sold_by_the_gram_take_the_same_weight_in_grams() =>
        Assert.Equal(1_234_000, ScaleReading.Parse("ST,GS,+0001.234kg")!.In("g"));

    [Theory]
    [InlineData("US,GS,+0001.234kg", ScaleState.Moving)]
    [InlineData("OL,GS,+9999.999kg", ScaleState.Overloaded)]
    [InlineData("ST,GS,+0000.000kg", ScaleState.Empty)]
    [InlineData("ST,GS,-0000.120kg", ScaleState.BelowZero)]
    public void Anything_else_gives_no_weight_to_charge(string line, ScaleState state)
    {
        var reading = ScaleReading.Parse(line)!;
        Assert.Equal((state, (long?)null), (reading.State, reading.In("kg")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0.234kg")]
    [InlineData("T,GS,+0001.234kg")]
    [InlineData("ST,GS,+0001.234lb")]
    [InlineData("ST,GS,+00x1.234kg")]
    [InlineData("ST,GS,+1.2.3kg")]
    [InlineData("ST,GS,kg")]
    [InlineData("ST,GS,+99999999999999999999999999999kg")]
    public void A_torn_or_foreign_line_is_no_reading(string line) => Assert.Null(ScaleReading.Parse(line));

    [Fact]
    public void A_weight_is_never_a_count() => Assert.Null(ScaleReading.Parse("ST,GS,+0001.000kg")!.In("each"));
}
