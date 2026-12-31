using Shopper.Tests.Support;
using static Shopper.Tests.Support.WebCounter;

namespace Shopper.Tests.Server;

/// <summary>Enter can come before the suggestions, so the box itself must tell a typed name from a code nobody registered.</summary>
public sealed class UnknownScanTests
{
    [Fact]
    public async Task An_unregistered_code_never_sells_the_product_it_resembles()
    {
        await using var db = await Database.EmptyAsync();
        var counter = await OpenAsync(db);
        await PackLabels.SeedAsync(db);
        await db.RunAsync("UPDATE product SET sku='A1001', name='Torch XB2001' WHERE sku='KEY-SOAP'");
        // The start of an SKU, of a pack's barcode, and of a word in a name.
        foreach (var code in new[] { "A100", "MILO-4", "TRAY-", "TRAY-60", "XB200", "tomat-", "INDOMIE-" })
            await RefusedAsync("PRODUCT_UNKNOWN", () => counter.ScanAsync(code));
        Assert.Empty((await counter.ReadAsync()).Basket.Lines);
    }

    [Theory]
    [InlineData("TRAY-6", "Milo tin 400 g", 6_000)]
    [InlineData("milo-400", "Milo tin 400 g", 1_000)]
    [InlineData("MILO-400B", "Cowbell milk powder 400 g", 1_000)]
    [InlineData("Milo", "Milo tin 400 g", 1_000)]
    [InlineData("royal aroma rice 5 kg", "Royal Aroma rice 5 kg", 1_000)]
    [InlineData("eggs 30", "Eggs, crate of 30", 1_000)]
    public async Task Exact_codes_packs_and_quickly_typed_names_still_sell(string typed, string name, long quantity)
    {
        await using var db = await Database.EmptyAsync();
        var counter = await OpenAsync(db);
        await PackLabels.SeedAsync(db);
        await counter.ScanAsync(typed);
        var line = (await counter.ReadAsync()).Quote.Lines.Single();
        Assert.Equal((name, quantity), (line.Name, line.Draft.QuantityThousandths));
    }

    [Fact]
    public async Task A_name_that_fits_several_products_is_left_to_the_cashier()
    {
        await using var db = await Database.EmptyAsync();
        var counter = await OpenAsync(db);
        await RefusedAsync("PRODUCT_AMBIGUOUS", () => counter.ScanAsync("royal aroma rice"));
        Assert.Empty((await counter.ReadAsync()).Basket.Lines);
    }
}
