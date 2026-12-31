using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shopper.Domain.Shifts;

/// <param name="SessionId">The sign-in that closed it, whose proof goes with the upload.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ClosedShiftSnapshot(Guid OrgId, Guid SessionId, ZReport Report);

/// <summary>The one upload of a shift, in v1's shape. Its first version came before the account lines.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShiftClosedEvent(int V, string Type, ClosedShiftSnapshot Shift)
{
    public const int Version = 2;
    public const string Recorded = "shift.closed";

    public static ShiftClosedEvent Of(Guid orgId, Guid sessionId, ZReport report) =>
        new(Version, Recorded, new(orgId, sessionId, report with { Account = report.OnAccount }));

    public static ShiftClosedEvent Decode(JsonElement raw)
    {
        try
        {
            var read = raw.Deserialize(DomainJson.Default.ShiftClosedEvent) ?? throw Invalid();
            var report = read.Shift.Report;
            if (
                read.V is not (1 or Version)
                || read.Type != Recorded
                || (read.V == Version && report.Account is null)
                || report.Kind != ZReport.Closed
                || report.ShiftId.Version != 7
                || report.AppVersion.Length == 0
                || !(report.Anchor.Hash.Length == 64 && report.Anchor.Hash.All(char.IsAsciiHexDigitLower))
                || Missing(report.Tenders)
                || Missing(report.Movements)
                || Missing(report.Variances)
                || Missing(report.Cashiers)
            )
                throw Invalid();
            return Of(read.Shift.OrgId, read.Shift.SessionId, report);
        }
        catch (JsonException)
        {
            throw Invalid();
        }
    }

    /// <summary>A list promises its items in its type only; what was sent may still hold a null.</summary>
    private static bool Missing<T>(List<T> items)
        where T : class => items.Exists(item => item is null);

    private static RuleException Invalid() => new("INVALID_EVENT", "This is not a closed shift this server can read.");
}
