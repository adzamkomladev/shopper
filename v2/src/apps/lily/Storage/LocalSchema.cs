using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace Shopper.Desktop.Storage;

/// <summary>
/// The till's schema, step by step, numbered in the file itself (<c>PRAGMA user_version</c>). Steps 1 to 15 are v1's, so
/// its files open here unchanged. A shipped step is never edited: add the next number.
/// </summary>
internal static class LocalSchema
{
    public static readonly int Latest = Names().Count;

    public static void Apply(SqliteConnection db)
    {
        var version = Version(db);
        if (version > Latest)
            throw new LocalStoreException("This till's data was written by a newer Shopper. Install the newer version.");
        foreach (var name in Names().Skip(version))
            Step(db, name);
    }

    public static int Version(SqliteConnection db) => (int)db.First($"PRAGMA user_version", r => r.GetInt64(0));

    /// <summary>A step and its number commit together, so a power cut repeats a step from its start or not at all.</summary>
    private static void Step(SqliteConnection db, string name)
    {
        using var transaction = db.BeginTransaction(deferred: false);
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        using var command = db.CreateCommand();
        command.CommandText = $"{reader.ReadToEnd()}\nPRAGMA user_version = {int.Parse(name, CultureInfo.InvariantCulture)};";
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private static List<string> Names() =>
        [
            .. Assembly
                .GetExecutingAssembly()
                .GetManifestResourceNames()
                .Where(n => n.Length == 4 && n.All(char.IsAsciiDigit))
                .Order(StringComparer.Ordinal),
        ];
}
