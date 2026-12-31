using Shopper.Application.Reports;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> SettingsAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT s.id,s.name,to_char(s.opens_at,'HH24:MI'),to_char(s.closes_at,'HH24:MI'),s.xmin::text,
              (SELECT string_agg(name,', ' ORDER BY name) FROM branch WHERE org_id=s.org_id AND store_id=s.id)
            FROM store s WHERE s.org_id={Org} AND s.name ILIKE {Pattern} AND ({Target}::text IS NULL OR s.id::text={Target})
            ORDER BY s.name,s.id LIMIT {Limit} OFFSET {Offset}
            """,
            r =>
            {
                var actions = new List<DeskAction>();
                if (May("store.write"))
                    actions.Add(new("edit", "Edit store", Hours(r.GetString(1), r.GetString(2), r.GetString(3))));
                if (May("branch.write"))
                    actions.Add(new("branch", "Add branch", [new("name", "Branch name")]));
                return new DeskRow(
                    r.GetGuid(0).ToString(),
                    r.GetString(1),
                    r.Text(5) ?? "No branches",
                    $"{r.GetString(2)} – {r.GetString(3)}",
                    r.GetString(4),
                    [.. actions]
                );
            },
            ct
        );
        return new(
            "Opening and closing times use Accra time. Changes apply to the next scheduled day.",
            May("store.write") ? [new("add", "Add store", Hours("", "07:00", "21:00"))] : [],
            rows
        );

        static DeskField[] Hours(string name, string opens, string closes) =>
            [new("name", "Store name", name), new("opens", "Opens", opens, "time"), new("closes", "Closes", closes, "time")];
    }

    private async Task StoreAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var v = edit.Values;
        var name = v["name"];
        if (edit.Action == "branch")
        {
            await Db.ExecuteAsync($"INSERT INTO branch(org_id,store_id,name) VALUES({Org},{Guid.Parse(edit.Id)},{name})", ct);
            return;
        }
        if (
            !TimeOnly.TryParseExact(v["opens"], "HH:mm", out var opens)
            || !TimeOnly.TryParseExact(v["closes"], "HH:mm", out var closes)
            || opens >= closes
        )
            throw new RuleException("MALFORMED", "Enter opening and closing times like 07:00 and 21:00. Closing must be later.");
        if (edit.Action == "add")
        {
            await Db.ExecuteAsync(
                $"INSERT INTO store(id,org_id,name,opens_at,closes_at) VALUES({edit.RequestId},{Org},{name},{opens},{closes})",
                ct
            );
            await StoreDays.QueueAsync(scope, edit.RequestId, Accra.Day(DateTimeOffset.UtcNow), ct);
            return;
        }
        await Db.ExecuteAsync(
            $"""
            UPDATE store SET name={name},opens_at={opens},closes_at={closes},updated_at=now()
            WHERE org_id={Org} AND id={Guid.Parse(edit.Id)}
            """,
            ct
        );
    }
}
