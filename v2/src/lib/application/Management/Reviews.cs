using Shopper.Contracts;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> ReviewsAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT id,author_name,rating,comment,flag_reason,xmin::text FROM order_review WHERE org_id={Org} AND status='flagged'
              AND (cardinality({Branches})=0 OR branch_id=ANY({Branches})) AND ({Target}::text IS NULL OR id::text={Target})
              AND (comment ILIKE {Pattern} OR author_name ILIKE {Pattern})
            ORDER BY created_at,id LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                r.GetString(1),
                $"{r.Text(4)} · {r.Text(3)}",
                $"{r.GetInt32(2)} / 5",
                r.GetString(5),
                [new("publish", "Publish", [], true), new("reject", "Reject", [], true)]
            ),
            ct
        );
        return new("Check flagged reviews for personal details before publishing.", [], rows);
    }

    private async Task ModerateAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var order = await Db.FirstAsync(
            $"""
            UPDATE order_review SET status={(edit.Action == "publish" ? "published" : "rejected")},
              published_at=CASE WHEN {edit.Action
                == "publish"} THEN now() END,decided_at=now(),decided_by={Actor},updated_at=now()
            WHERE org_id={Org} AND id={Guid.Parse(edit.Id)} AND status='flagged' RETURNING order_id
            """,
            r => r.GetGuid(0),
            ct
        );
        var key = $"review-{order}";
        if (await scope.OwnedAsync(key, "order-review", ct) == "waiting")
            scope.Stage(new CaseMoved(Org, "order-review", order, key, true));
    }
}
