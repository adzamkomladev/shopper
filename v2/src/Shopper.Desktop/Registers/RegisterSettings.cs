using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Storage;
using Shopper.Domain.Refunds;

namespace Shopper.Desktop.Registers;

/// <summary>How the shop set this till up, in v1's own shape. Older rows leave out what came later.</summary>
internal sealed record RegisterSettings(
    string? StoreName = null,
    string? RegisterName = null,
    bool RequirePinForReturns = false,
    int ReturnWindowDays = 30
)
{
    public RefundPolicy Returns => new(ReturnWindowDays, RequirePinForReturns);

    /// <summary>A row that cannot be read must never stop a sale: the till runs on its defaults until it is saved again.</summary>
    public static RegisterSettings Read(SqliteConnection db, RegisterFile register)
    {
        var saved = db.First(
            $"SELECT payload FROM till_setting WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}",
            r => r.GetString(0)
        );
        try
        {
            return saved is null ? new() : JsonSerializer.Deserialize(saved, LocalJson.Default.RegisterSettings) ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }
}
