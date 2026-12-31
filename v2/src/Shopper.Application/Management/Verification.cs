using Shopper.Contracts;
using Shopper.Persistence;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> GatewaysAsync(CancellationToken ct)
    {
        var choices = new[] { "paystack", "hubtel" }
            .Where(name => Gateways.For(name) != null)
            .Select(x => new DeskOption(x, x))
            .ToArray();
        var rows = await Db.QueryAsync(
            $"SELECT momo_provider,xmin::text FROM org WHERE id={Org}",
            r =>
            {
                var current = r.GetString(0);
                var ready = Gateways.For(current) != null;
                return new DeskRow(
                    Org.ToString(),
                    current,
                    "Mobile money",
                    ready ? "Configured" : "Connection unavailable",
                    r.GetString(1),
                    choices.Length > 0
                        ?
                        [
                            new(
                                "change",
                                "Change provider",
                                [Choice("provider", "Provider", choices, ready ? current : null)],
                                true
                            ),
                        ]
                        : []
                );
            },
            ct
        );
        return new("Changes apply to new collections. Existing payments and refunds keep their original provider.", [], rows);
    }

    private Task GatewayAsync(DeskEdit edit, CancellationToken ct) =>
        Db.ExecuteAsync($"UPDATE org SET momo_provider={edit.Values["provider"]} WHERE id={Org}", ct);

    private async Task<Section> BusinessAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT id,business_name,status,version,submitted_at,expires_on FROM kyb_case WHERE org_id={Org}
              AND (business_name ILIKE {Pattern} OR status ILIKE {Pattern})
            ORDER BY updated_at DESC,id LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                r.Text(1) ?? "Business details",
                $"Version {r.GetInt32(3)} · Submitted {r.Maybe<DateTimeOffset>(4):dd MMM yyyy} · Expires {r.Maybe<DateOnly>(5):dd MMM yyyy}",
                r.GetString(2),
                "",
                []
            ),
            ct
        );
        return new(
            "Track business verification here. Submit supporting evidence through the existing onboarding service.",
            [],
            rows
        );
    }
}
