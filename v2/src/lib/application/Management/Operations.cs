using Shopper.Application.Archives;
using Shopper.Application.Reports;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private static DeskAction StatementAction(string frequency, int day, string[] channels, long floor) =>
        new(
            "statements",
            "Customer statements",
            [
                Choice("schedule", "Schedule", [new("off", "Off"), new("monthly", "Monthly")], frequency),
                new("day", "Day of month (1–28)", day.ToString()),
                Choice(
                    "channels",
                    "Send by",
                    [new("sms", "SMS"), new("email", "Email"), new("both", "Email and SMS")],
                    channels.Length > 1 ? "both" : channels.FirstOrDefault() ?? "email"
                ),
                new("minimum", "Minimum balance", Money.ToInput(floor), "money"),
            ],
            true
        );

    private static async Task ScheduleAsync(CommandScope scope, Dictionary<string, string> v, CancellationToken ct)
    {
        var settings = new StatementSettings(
            v["schedule"],
            int.TryParse(v["day"], out var n) ? n : 0,
            v["channels"] == "both" ? ["email", "sms"] : [v["channels"]],
            v["minimum"]
        );
        var saved = await StatementSchedule.ApplyAsync(scope, settings, ct);
        await scope.AuditAsync("statement.settings.set", saved.Audit!, ct);
    }

    private async Task<Section> ExportsAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT id,status,created_at,rows,missing_blobs,error,requested_by={Actor},
              EXISTS(SELECT FROM archive_file f WHERE f.org_id=e.org_id AND f.key='exports/'||e.id::text||'/archive.shopper')
            FROM export_job e WHERE org_id={Org}
              AND (status ILIKE {Pattern} OR id::text ILIKE {Pattern})
            ORDER BY created_at DESC,id LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                $"Archive · {r.Time(2):dd MMM yyyy HH:mm}",
                $"{r.GetInt64(3)} rows · {(r.GetBoolean(7) ? "Signed and verified" : $"{r.GetInt32(4)} files to check in storage")} · {r.GetGuid(0)} {r.Text(5)}",
                r.GetString(1),
                "",
                r.GetString(1) == "inventoried" && r.GetBoolean(6) ? [new("download", "Download archive", [])] : []
            ),
            ct
        );
        return new(
            "Start an inventory, then download your signed archive. The first download captures the shop. Check the file before moving.",
            [new("start", "Start inventory", [], true)],
            rows
        );
    }

    private static async Task ExportAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        if (edit.Action != "start" || edit.Id != "")
            throw Denied();
        var result = await ArchiveExports.StartAsync(scope, edit.RequestId, ct);
        if (result.Audit != null)
            await scope.AuditAsync("export.archive.start", result.Audit, ct);
    }

    private async Task<Section> OnlineAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT name,online_orders,online_buffer,relay_published_at,relay_error,xmin::text FROM org WHERE id={Org}
            """,
            r => new DeskRow(
                Org.ToString(),
                r.GetString(0),
                $"Hold back {Quantity.Format(r.GetInt32(2))} per product · {r.Text(4) ?? r.Maybe<DateTimeOffset>(3)?.ToString("dd MMM HH:mm") ?? "No publication yet"}",
                r.GetBoolean(1) ? "Enabled" : "Off",
                r.GetString(5),
                [
                    new(
                        "edit",
                        "Online order settings",
                        [
                            Choice(
                                "enabled",
                                "Publish through the box relay",
                                [new("yes", "Enabled"), new("no", "Off")],
                                r.GetBoolean(1) ? "yes" : "no"
                            ),
                            new("buffer", "Keep in store (whole units)", Quantity.Format(r.GetInt32(2))),
                        ],
                        true
                    ),
                ]
            ),
            ct
        );
        return new(
            "These settings are for the existing box relay. Check the last publication before taking orders. Only listed stock leaves the shop.",
            [],
            rows
        );
    }

    private async Task OnlineSettingsAsync(DeskEdit edit, CancellationToken ct)
    {
        if (!int.TryParse(edit.Values["buffer"], out var units) || units is < 0 or > 1000000)
            throw new RuleException("MALFORMED", "Enter the number of whole units to hold back.");
        var on = edit.Values["enabled"] == "yes";
        await Db.ExecuteAsync(
            $"""
            UPDATE relay_published SET hash='' WHERE org_id={Org} AND {on}
              AND EXISTS(SELECT FROM org WHERE id={Org} AND NOT online_orders)
            """,
            ct
        );
        await Db.ExecuteAsync(
            $"""
            UPDATE org SET online_orders={on},online_buffer={units * 1000},
              relay_error=CASE WHEN online_orders OR NOT {on} THEN relay_error END,
              relay_published_at=CASE WHEN online_orders OR NOT {on} THEN relay_published_at END,updated_at=now() WHERE id={Org}
            """,
            ct
        );
    }
}
