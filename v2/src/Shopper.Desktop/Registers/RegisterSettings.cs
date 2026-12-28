using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Storage;
using Shopper.Domain.Refunds;

namespace Shopper.Desktop.Registers;

/// <param name="Model">"epson", "xprinter" or "bixolon": they differ in how they cut and draw.</param>
public sealed record Printer(string Model, PrinterConnection Connection);

/// <param name="Kind">"network" has a host and a port, "usb" the name Windows gives it, "serial" a port and its speed.</param>
public sealed record PrinterConnection(
    string Kind,
    string? Host = null,
    int? Port = null,
    string? PrinterName = null,
    string? Path = null,
    int? BaudRate = null
)
{
    public string Describe() =>
        Kind switch
        {
            "network" => $"{Host}:{Port}",
            "usb" => PrinterName!,
            _ => $"{Path} @ {BaudRate}",
        };
}

/// <summary>
/// How the shop set this till up, in v1's own shape. Older rows leave out what came later. The scanner, the display, the
/// drawer's limit and the cart have no screen in v2 yet: what v1 saved for them is kept.
/// </summary>
public sealed record RegisterSettings(
    string? StoreName = null,
    string? RegisterName = null,
    bool PrintAutomatically = true,
    int PaperMm = 80,
    bool ClearCartAfterSale = true,
    bool RequirePinForReturns = false,
    int ReturnWindowDays = 30,
    long VarianceThreshold = 50_000,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] Printer? Printer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] JsonElement? Scanner = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] JsonElement? Display = null
)
{
    [JsonIgnore]
    public RefundPolicy Returns => new(ReturnWindowDays, RequirePinForReturns);

    internal static RegisterSettings Read(SqliteConnection db, RegisterFile register) => Saved(db, register).Value;

    /// <summary>A row that cannot be read must never stop a sale: the till runs on its defaults until it is saved again.</summary>
    internal static SavedSettings Saved(SqliteConnection db, RegisterFile register)
    {
        var defaults = new SavedSettings(0, new(register.BranchName, register.RegisterName));
        var saved = db.First(
            $"SELECT revision, payload FROM till_setting WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}",
            r => (Revision: r.GetInt32(0), Payload: r.GetString(1))
        );
        try
        {
            return
                saved.Payload is { } payload
                && JsonSerializer.Deserialize(payload, LocalJson.Default.RegisterSettings) is { } value
                ? new(saved.Revision, value)
                : defaults;
        }
        catch (JsonException)
        {
            return defaults;
        }
    }
}

/// <param name="Revision">Goes up with every save, so two people changing the settings cannot undo each other unseen.</param>
public sealed record SavedSettings(int Revision, RegisterSettings Value);
