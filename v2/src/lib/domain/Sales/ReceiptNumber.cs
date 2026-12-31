using System.Globalization;
using System.Text.RegularExpressions;

namespace Shopper.Domain.Sales;

public sealed record ReceiptBlock(int Start, int End);

/// <summary>"BR1-T1-000123": branch, register, then the register's running number. "X" marks one taken with no block left.</summary>
public static partial class ReceiptNumber
{
    [GeneratedRegex("^BR[0-9]+-T[0-9]+-X?[0-9]{6,}$")]
    private static partial Regex Shape();

    public static bool IsValid(string number) => Shape().IsMatch(number);

    public static string Format(string branchCode, string deviceCode, long number, bool overflow) =>
        $"{branchCode}-{deviceCode}-{(overflow ? "X" : "")}{number.ToString("D6", CultureInfo.InvariantCulture)}";

    /// <summary>The next number after <paramref name="lastUsed"/> in the register's blocks, or null when they are used up.</summary>
    public static int? Next(IEnumerable<ReceiptBlock> blocks, int lastUsed)
    {
        var block = blocks.FirstOrDefault(b => b.End > lastUsed);
        return block is null ? null : Math.Max(block.Start, lastUsed + 1);
    }
}
