using System.Text;

namespace Shopper.Desktop.Printing;

/// <summary>
/// What a printer with plain letters makes of the others. The published till carries no Unicode tables of its own, so asking
/// .NET to take the accents off would quietly change nothing.
/// </summary>
internal static class Letters
{
    /// <summary>Each group is a plain letter, then the letters it stands for.</summary>
    private const string Groups =
        "AÀÁÂÃÄÅĀĂĄǍẠẢẤẦẨẪẬẮẰẲẴẶ CÇĆĈĊČ DĎ EÈÉÊËĒĔĖĘĚẸẺẼẾỀỂỄỆ GĜĞĠĢ HĤ IÌÍÎÏĨĪĬĮİǏỈỊ JĴ KĶ LĹĻĽ NÑŃŅŇ"
        + " OÒÓÔÕÖŌŎŐǑỌỎỐỒỔỖỘỚỜỞỠỢ RŔŖŘ SŚŜŞŠȘ TŢŤȚ UÙÚÛÜŨŪŬŮŰŲǓǕǗǙǛỤỦỨỪỬỮỰ WŴẀẂẄ YÝŶŸỲỴỶỸ ZŹŻŽ"
        + " aàáâãäåāăąǎạảấầẩẫậắằẳẵặ cçćĉċč dď eèéêëēĕėęěẹẻẽếềểễệ gĝğġģ hĥ iìíîïĩīĭįǐỉị jĵ kķ lĺļľ nñńņň"
        + " oòóôõöōŏőǒọỏốồổỗộớờởỡợ rŕŗř sśŝşšſș tţťț uùúûüũūŭůűųǔǖǘǚǜụủứừửữự wŵẁẃẅ yýÿŷỳỵỷỹ zźżž";

    public static readonly Dictionary<int, string> Plain = new(
        Groups
            .Split(' ')
            .SelectMany(group => group[1..].EnumerateRunes().Select(letter => KeyValuePair.Create(letter.Value, group[..1])))
    )
    {
        ['₵'] = "GHS",
        ['…'] = "...",
        ['™'] = "TM",
        // The space that keeps words together, and a mark typed after its letter.
        [0xA0] = " ",
        [0x300] = "",
        [0x301] = "",
        [0x302] = "",
        [0x303] = "",
        [0x308] = "",
        [0x327] = "",
    };
}
