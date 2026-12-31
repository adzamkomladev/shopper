using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Stock;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Stock;

internal sealed record StockChanges(Dictionary<Guid, long> Deltas, Guid[] Skipped)
{
    public static async Task<StockChanges> CalculateAsync(
        CommandScope scope,
        Guid branch,
        StockDocument document,
        DateTimeOffset at,
        bool restored,
        CancellationToken ct,
        DateTimeOffset[]? lineTimes = null
    )
    {
        var ids = document.Lines.Select(l => l.ProductId).ToArray();
        // A shared count sheet can span a trading day. Each shelf was counted at its own time.
        var times = lineTimes ?? Enumerable.Repeat(at, ids.Length).ToArray();
        // A count that agreed with the books still supersedes older counts. It left no movement, only its document.
        // As in v1, a late receipt adds stock even if a newer count already included those goods.
        var rows = await scope.Db.QueryAsync(
            $"""
            SELECT p.id, coalesce(sum(m.quantity_thousandths) FILTER (WHERE m.occurred_at <= input.counted_at), 0)::bigint,
              EXISTS (
                SELECT 1 FROM stock_document d, jsonb_array_elements(d.payload->'lines') line
                WHERE d.org_id = {scope.OrgId} AND d.branch_id = {branch} AND d.kind = 'count'
                  AND d.occurred_at > input.counted_at AND line->>'productId' = p.id::text
                  AND coalesce((line->>'at')::timestamptz, d.occurred_at) > input.counted_at
              )
            FROM unnest({ids}::uuid[], {times}::timestamptz[]) AS input(product_id,counted_at)
            JOIN product p ON p.org_id = {scope.OrgId} AND p.id = input.product_id
            LEFT JOIN stock_movement m ON m.org_id = p.org_id AND m.product_id = p.id AND m.branch_id = {branch}
            GROUP BY p.id, input.counted_at
            """,
            r => (Id: r.GetGuid(0), Before: r.GetInt64(1), Newer: r.GetBoolean(2)),
            ct
        );
        if (rows.Count != ids.Length)
            throw new RuleException("INVALID_REFERENCE", "This stock document names an unknown product.");
        var skipped = rows.Where(row => document.Kind == StockDocument.Count && row.Newer).Select(row => row.Id).ToHashSet();
        if (!restored && skipped.Count > 0)
            throw new RuleException(
                "SUPERSEDED",
                "A newer count exists at this branch. Nothing in this count was applied. Recount every item."
            );
        var before = rows.ToDictionary(row => row.Id, row => row.Before);
        var deltas = document
            .Lines.Where(l => !skipped.Contains(l.ProductId))
            .ToDictionary(
                l => l.ProductId,
                l => l.QuantityThousandths ?? checked(l.CountedThousandths!.Value - before[l.ProductId])
            );
        return new StockChanges(deltas, [.. skipped]);
    }

    public AcceptedStock Describe(StockDocument document, DateTimeOffset at) =>
        new(
            document.Id,
            document.Kind,
            at,
            [
                .. document
                    .Lines.Where(l => !Skipped.Contains(l.ProductId))
                    .Select(l =>
                    {
                        var delta = Deltas.GetValueOrDefault(l.ProductId);
                        return new StockChange(l.ProductId, delta, l.CountedThousandths - delta, l.CountedThousandths);
                    }),
            ],
            Skipped.Length == 0 ? null : Skipped
        );
}
