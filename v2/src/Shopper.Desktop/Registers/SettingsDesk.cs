using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;

namespace Shopper.Desktop.Registers;

/// <summary>Changes how this till is set up. The codes that start with SETTINGS_ name the box that is wrong.</summary>
public sealed class SettingsDesk(RegisterFile register, LocalStore store, LocalCommands commands, TillClock clock)
{
    public static readonly int[] Speeds = [9_600, 19_200, 38_400, 57_600, 115_200];

    public Task<SavedSettings> ReadAsync() => store.ReadAsync(db => RegisterSettings.Saved(db, register));

    /// <param name="revision">The revision the person was looking at when they changed it.</param>
    public Task SaveAsync(Cashier cashier, RegisterSettings next, int revision)
    {
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.ShopSettings, server);
        Check(next);
        return commands.RunAsync("till.settings.save", cashier.Actor(device), db =>
        {
            var before = RegisterSettings.Saved(db, register);
            if (before.Revision != revision)
                throw new RuleException("REVISION_STALE", "Settings changed on this register. Reload and retry.");
            var payload = JsonSerializer.Serialize(next, LocalJson.Default.RegisterSettings);
            db.Execute(
                $"""
                INSERT INTO till_setting (org_id, device_id, revision, payload, updated_at)
                VALUES ({register.OrgId}, {register.DeviceId}, {revision + 1}, {payload}, {at})
                ON CONFLICT (org_id, device_id) DO UPDATE SET
                  revision = excluded.revision, payload = excluded.payload, updated_at = excluded.updated_at
                """
            );
            // The audit log hides anything called a pin, so what a manager most wants to know is said in other words too.
            var audit = new JsonObject
            {
                ["revision"] = revision + 1,
                ["returnsNeedManagerApproval"] = Change(before.Value.RequirePinForReturns, next.RequirePinForReturns),
                ["returnWindowDays"] = Change(before.Value.ReturnWindowDays, next.ReturnWindowDays),
            };
            return (
                revision + 1,
                new LocalAudit(audit, "till_setting", register.DeviceId)
                {
                    Before = JsonSerializer.SerializeToNode(before.Value, LocalJson.Default.RegisterSettings),
                    After = JsonNode.Parse(payload),
                }
            );
        });
    }

    private static JsonObject Change(JsonNode before, JsonNode after) => new() { ["before"] = before, ["after"] = after };

    /// <summary>What a printer needs before anything can be sent to it, for a test page as much as for saving.</summary>
    public static void Check(Printer printer)
    {
        var to = printer.Connection;
        if (to.Kind == "network" && !IsHost(to.Host))
            throw new RuleException("SETTINGS_HOST", "Enter an IP address like 192.168.1.50 or a host name.");
        if (to.Kind == "network" && to.Port is not (>= 1 and <= 65_535))
            throw new RuleException("SETTINGS_PORT", "Enter a port from 1 to 65535.");
        if (to.Kind == "usb" && !Named(to.PrinterName, 128))
            throw new RuleException("SETTINGS_NAME", "Enter the printer’s name as Windows lists it.");
        if (to.Kind == "serial" && !Named(to.Path, 128))
            throw new RuleException("SETTINGS_PATH", "Enter the port, like COM3.");
        if (to.Kind == "serial" && !Speeds.Contains(to.BaudRate ?? 0))
            throw new RuleException("SETTINGS_SPEED", "Choose a speed.");
    }

    private static void Check(RegisterSettings next)
    {
        if (!Named(next.StoreName, 100))
            throw new RuleException("SETTINGS_STORE", "Enter the shop’s name.");
        if (!Named(next.RegisterName, 100))
            throw new RuleException("SETTINGS_REGISTER", "Enter this till’s name.");
        if (next.ReturnWindowDays is < 0 or > 365)
            throw new RuleException("SETTINGS_DAYS", "Enter a whole number of days from 0 to 365.");
        if (next.Printer is not { } printer)
            return;
        Check(printer);
        // A scanner keeps its port open, so a printer on the same one would fail every time.
        if (printer.Connection.Path is { } path && (path == PathOf(next.Scanner) || path == PathOf(next.Display)))
            throw new RuleException("SETTINGS_PATH", "The scanner or the customer display already uses this port.");
    }

    private static string? PathOf(JsonElement? device) =>
        device is { ValueKind: JsonValueKind.Object } known && known.TryGetProperty("path", out var path)
            ? path.GetString()
            : null;

    private static bool Named(string? text, int longest) =>
        text is { Length: > 0 } && text.Trim() == text && text.Length <= longest;

    /// <summary>A run of digits and dots is an address, so 999.1.1.1 is a mistake and not a strange name.</summary>
    private static bool IsHost(string? host) =>
        host is { Length: > 0 }
        && (
            host.All(c => char.IsAsciiDigit(c) || c == '.')
                ? host.Count(c => c == '.') == 3 && IPAddress.TryParse(host, out _)
                : Uri.CheckHostName(host) == UriHostNameType.Dns
        );
}
