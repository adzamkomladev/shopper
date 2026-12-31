namespace Shopper.Application.Catalogue;

/// <summary>What someone typed, made safe for LIKE: a % they type is a percent sign, not a wildcard.</summary>
internal static class SearchText
{
    public static string[] Words(string text) =>
        [.. text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => $"%{Escape(w)}%")];

    public static string Escape(string text) => text.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
}
