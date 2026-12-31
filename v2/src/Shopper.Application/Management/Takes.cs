using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> TakesAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT t.id,b.name,t.status,t.created_at,coalesce(c.name,'All products'),count(l.id),count(l.counted_at),t.xmin::text
            FROM stock_take t JOIN branch b ON b.org_id=t.org_id AND b.id=t.branch_id
            LEFT JOIN category c ON c.org_id=t.org_id AND c.id=t.category_id
            JOIN stock_take_line l ON l.org_id=t.org_id AND l.take_id=t.id
            WHERE t.org_id={Org} AND (cardinality({Branches})=0 OR t.branch_id=ANY({Branches}))
              AND ({Target}::text IS NULL OR t.id::text={Target})
              AND (b.name ILIKE {Pattern} OR c.name ILIKE {Pattern} OR t.status ILIKE {Pattern})
            GROUP BY t.id,t.xmin,b.name,c.name ORDER BY t.status='open' DESC,t.created_at DESC,t.id LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                r.GetString(1),
                $"{r.GetString(4)} · {r.Time(3):dd MMM yyyy HH:mm} · {r.GetString(2)}",
                $"{r.GetInt64(6)} of {r.GetInt64(5)} counted",
                r.GetString(7),
                r.GetString(2) == "open" && May("stock.write")
                    ? [new("post", "Post stocktake", [], true), new("cancel", "Cancel stocktake", [], true)]
                    : []
            ),
            ct
        );
        const string help =
            "One open stocktake per branch. Record quantities in Count sheets, then sync all tills before posting.";
        if (!May("stock.write"))
            return new(help, [], rows);
        var branches = await Db.QueryAsync(
            $"SELECT id,name FROM branch WHERE org_id={Org} AND (cardinality({Branches})=0 OR id=ANY({Branches})) ORDER BY name,id",
            r => new DeskOption(r.GetGuid(0).ToString(), r.GetString(1)),
            ct
        );
        if (branches.Count == 0)
            return new("Add a branch before you start counting.", [], rows);
        var categories = await Db.QueryAsync(
            $"SELECT id,name FROM category WHERE org_id={Org} ORDER BY name,id",
            r => new DeskOption(r.GetGuid(0).ToString(), r.GetString(1)),
            ct
        );
        return new(
            help,
            [
                new(
                    "start",
                    "Start stocktake",
                    [
                        Choice("branch", "Branch", [.. branches]),
                        new("category", "Products", "", "choice", [new("", "All products"), .. categories], false),
                    ]
                ),
            ],
            rows
        );
    }

    private async Task<Section> SheetAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT l.id,p.name,p.sku,b.name,p.base_unit,l.counted_thousandths,l.xmin::text,u.name,l.counted_at
            FROM stock_take_line l JOIN stock_take t ON t.org_id=l.org_id AND t.id=l.take_id
            JOIN branch b ON b.org_id=t.org_id AND b.id=t.branch_id
            JOIN product p ON p.org_id=l.org_id AND p.id=l.product_id
            LEFT JOIN "user" u ON u.org_id=l.org_id AND u.id=l.counted_by
            WHERE l.org_id={Org} AND t.status='open' AND (cardinality({Branches})=0 OR t.branch_id=ANY({Branches}))
              AND ({Target}::text IS NULL OR l.id::text={Target})
              AND (p.name ILIKE {Pattern} OR p.sku ILIKE {Pattern} OR b.name ILIKE {Pattern})
            ORDER BY l.counted_at IS NOT NULL,b.name,p.name,l.id LIMIT {Limit} OFFSET {Offset}
            """,
            r =>
            {
                var count = r.Maybe<long>(5) is { } n ? Quantity.Format(n) : "";
                var detail = $"{r.GetString(2)} · {r.GetString(3)} · {r.GetString(4)}";
                if (count != "")
                    detail += $" · {r.Text(7)} at {r.Time(8):dd MMM HH:mm}";
                return new DeskRow(
                    r.GetGuid(0).ToString(),
                    r.GetString(1),
                    detail,
                    count == "" ? "Uncounted" : count,
                    r.GetString(6),
                    May("stock.write")
                        ?
                        [
                            new(
                                "count",
                                count == "" ? "Record count" : "Recount",
                                [new("quantity", "Counted quantity", count, "quantity")]
                            ),
                        ]
                        : []
                );
            },
            ct
        );
        return new(
            "Uncounted items come first. Enter zero for an empty shelf. A recount replaces the earlier figure and time.",
            [],
            rows
        );
    }

    private async Task TakeAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        if (edit.Action == "start")
        {
            var branch = Guid.Parse(edit.Values["branch"]);
            var category = edit.Values["category"] == "" ? (Guid?)null : Guid.Parse(edit.Values["category"]);
            scope.Context = scope.Context with { BranchId = branch };
            await Db.ExecuteAsync(
                $"""
                INSERT INTO stock_take(id,org_id,branch_id,scope,category_id,started_by)
                VALUES({edit.RequestId},{Org},{branch},{(category is null ? "full" : "category")},{category},{Actor})
                """,
                ct
            );
            var added = await Db.ExecuteAsync(
                $"""
                INSERT INTO stock_take_line(org_id,take_id,product_id)
                SELECT {Org},{edit.RequestId},id FROM product WHERE org_id={Org} AND archived_at IS NULL
                  AND ({category}::uuid IS NULL OR category_id={category})
                """,
                ct
            );
            if (added == 0)
                throw new RuleException("MALFORMED", "There are no active products to count in this selection.");
            return;
        }
        var id = Guid.Parse(edit.Id);
        if (edit.Action == "count")
        {
            if (!Quantity.TryParse(edit.Values["quantity"], out var quantity))
                throw new RuleException("MALFORMED", "Enter zero or a quantity with up to three decimal places.");
            var branch = await Db.FirstAsync(
                $"""
                WITH counted AS (
                    UPDATE stock_take_line SET counted_thousandths={quantity},counted_at=statement_timestamp(),
                      counted_by={Actor},updated_at=now() WHERE org_id={Org} AND id={id} RETURNING take_id
                )
                UPDATE stock_take SET updated_at=now() WHERE org_id={Org} AND id=(SELECT take_id FROM counted)
                  AND status='open' RETURNING branch_id
                """,
                r => r.GetGuid(0),
                ct
            );
            if (branch == Guid.Empty)
                throw Conflict();
            scope.Context = scope.Context with { BranchId = branch };
            return;
        }
        var posted = edit.Action == "post";
        var location = await Db.FirstAsync(
            $"""
            UPDATE stock_take SET status={(posted ? "posted" : "cancelled")},closed_by={Actor},closed_at=now(),updated_at=now()
            WHERE org_id={Org} AND id={id} AND status='open' RETURNING branch_id
            """,
            r => r.GetGuid(0),
            ct
        );
        if (location == Guid.Empty)
            throw Conflict();
        scope.Context = scope.Context with { BranchId = location };
        if (posted)
            await PostTakeAsync(scope, id, location, ct);
    }
}
