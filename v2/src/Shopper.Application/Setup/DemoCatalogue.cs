using Shopper.Domain.Catalogue;

namespace Shopper.Application.Setup;

internal sealed record DemoProduct(string Sku, string Name, string Unit, string TaxClass, string Barcode, long Price);

/// <summary>What an Accra supermarket has by the till. Loose goods are sold by the kilo with a scale label.</summary>
internal static class DemoCatalogue
{
    public static readonly IReadOnlyList<DemoProduct> Products =
    [
        Each("RICE-5KG", "Royal Aroma rice 5 kg", "6001240100011", 189_00),
        Each("RICE-1KG", "Royal Aroma rice 1 kg", "6001240100028", 41_50),
        Each("GARI-1KG", "Gari Ijebu 1 kg", "6034000120017", 24_00),
        Each("MILO-400", "Milo tin 400 g", "6034000120024", 68_90),
        Each("IDEAL-MILK", "Ideal evaporated milk 160 g", "6034000120031", 9_50),
        Each("COWBELL-400", "Cowbell milk powder 400 g", "6034000120048", 54_00),
        Each("SUGAR-1KG", "Tate & Lyle sugar 1 kg", "5010029000016", 21_80),
        Each("LIPTON-100", "Lipton Yellow Label 100 bags", "8712566451678", 39_90),
        Each("BREAD-TEA", "Tea bread, large", "6034000120055", 18_00),
        Each("BREAD-BUTTER", "Butter bread, large", "6034000120062", 22_00),
        Each("INDOMIE-CHK", "Indomie chicken 70 g", "6034000120079", 4_50),
        Each("INDOMIE-ONI", "Indomie onion chicken 120 g", "6034000120086", 7_20),
        Each("FRYTOL-1L", "Frytol vegetable oil 1 L", "6034000120093", 46_00),
        Each("PALM-OIL-1L", "Zomi palm oil 1 L", "6034000120109", 42_00),
        Each("GINO-400", "Gino tomato mix 400 g", "6034000120116", 19_90),
        Each("TASTY-TOM", "Tasty Tom tomato mix 70 g", "6034000120123", 4_20),
        Each("SARDINE-125", "Titus sardines 125 g", "6111069000123", 16_50),
        Each("MACKEREL-155", "Geisha mackerel 155 g", "6034000120130", 21_00),
        Each("MAGGI-CUBE", "Maggi shrimp cubes, 100", "6034000120147", 38_00),
        Each("SALT-1KG", "Annapurna iodated salt 1 kg", "6034000120154", 8_00),
        Each("VOLTIC-1.5", "Voltic water 1.5 L", "6034000120161", 6_50),
        Each("VOLTIC-500", "Voltic water 500 ml", "6034000120178", 3_00),
        Each("SOBOLO-500", "Sobolo 500 ml", "6034000120185", 10_00),
        Each("COKE-500", "Coca-Cola 500 ml", "5449000000996", 9_00),
        Each("FANTA-500", "Fanta orange 500 ml", "5449000011527", 9_00),
        Each("MALTA-330", "Malta Guinness 330 ml", "6034000120192", 11_00),
        Each("KALYPPO", "Kalyppo pineapple 250 ml", "6034000120208", 5_00),
        Each("PLANTAIN-CH", "Plantain chips 60 g", "6034000120215", 8_50),
        Each("DIGESTIVE", "McVitie's Digestive 400 g", "5000168001142", 34_00),
        Each("EGGS-30", "Eggs, crate of 30", "6034000120222", 72_00, TaxClasses.Exempt),
        Each("KEY-SOAP", "Key Soap bar", "6034000120239", 14_00),
        Each("OMO-900", "Omo washing powder 900 g", "6034000120246", 44_50),
        Each("PEPSODENT", "Pepsodent toothpaste 140 g", "6034000120253", 17_90),
        Each("T-ROLL-10", "T-Roll toilet paper, 10", "6034000120260", 36_00),
        Each("PAMPERS-M", "Pampers medium, 30", "8001841000015", 98_00),
        Loose("TOMATO", "Fresh tomatoes", "00001", 28_00),
        Loose("ONION", "Red onions", "00002", 22_00),
        Loose("YAM", "Pona yam", "00003", 16_50),
        Loose("PLANTAIN", "Ripe plantain", "00004", 14_00),
        Loose("TILAPIA", "Fresh tilapia", "00005", 62_00),
        Loose("CHICKEN", "Whole chicken", "00006", 58_00),
    ];

    private static DemoProduct Each(
        string sku,
        string name,
        string barcode,
        long pesewas,
        string taxClass = TaxClasses.Standard
    ) => new(sku, name, "each", taxClass, barcode, pesewas * Domain.Money.Pesewa);

    /// <summary>Unprocessed food is exempt from VAT.</summary>
    private static DemoProduct Loose(string sku, string name, string code, long pesewas) =>
        new(sku, name, "kg", TaxClasses.Exempt, code, pesewas * Domain.Money.Pesewa);
}
