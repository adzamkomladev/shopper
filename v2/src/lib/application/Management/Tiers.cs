using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> TiersAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT id,name,min_spend,earn_bps,xmin::text FROM loyalty_tier
            WHERE org_id={Org} AND archived_at IS NULL AND name ILIKE {Pattern} AND ({Target}::text IS NULL OR id::text={Target})
            ORDER BY min_spend DESC,earn_bps DESC,id LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                r.GetString(1),
                $"Spend at least {Money.Format(r.GetInt64(2))} in 365 days",
                $"{r.GetInt32(3)} basis points",
                r.GetString(4),
                [
                    new(
                        "edit",
                        "Edit tier",
                        TierFields(r.GetString(1), Money.ToInput(r.GetInt64(2)), r.GetInt32(3).ToString()),
                        true
                    ),
                    new("archive", "Archive tier", [], true),
                ]
            ),
            ct
        );
        return new(
            "New sales use the highest spending threshold reached. 100 basis points earns 1%. Past rewards stay unchanged.",
            [new("add", "Add tier", TierFields(), true)],
            rows
        );
    }

    private static DeskField[] TierFields(string name = "", string spend = "", string earn = "") =>
        [
            new("name", "Tier name", name),
            new("spend", "Minimum annual spend", spend, "money"),
            new("earn", "Earn rate (basis points)", earn),
        ];

    private async Task TierAsync(DeskEdit edit, CancellationToken ct)
    {
        if (edit.Action == "archive")
        {
            await Db.ExecuteAsync(
                $"UPDATE loyalty_tier SET archived_at=now(),updated_at=now() WHERE org_id={Org} AND id={Guid.Parse(edit.Id)}",
                ct
            );
            return;
        }
        var name = edit.Values["name"];
        var spend = Amount(edit.Values["spend"]);
        if (name.Length > 60 || spend < 0 || !int.TryParse(edit.Values["earn"], out var earn) || earn is < 1 or > 10000)
            throw new RuleException(
                "MALFORMED",
                "Use a name up to 60 characters, a non-negative spend and 1 to 10,000 basis points."
            );
        if (edit.Action == "add")
            await Db.ExecuteAsync(
                $"INSERT INTO loyalty_tier(org_id,name,min_spend,earn_bps) VALUES({Org},{name},{spend},{earn})",
                ct
            );
        else
            await Db.ExecuteAsync(
                $"""
                UPDATE loyalty_tier SET name={name},min_spend={spend},earn_bps={earn},updated_at=now()
                WHERE org_id={Org} AND id={Guid.Parse(edit.Id)}
                """,
                ct
            );
    }
}
