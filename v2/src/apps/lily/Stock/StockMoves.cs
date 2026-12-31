using Microsoft.Data.Sqlite;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain;

namespace Shopper.Desktop.Stock;

/// <summary>The last sale, return and stock document this till had recorded at one moment. Rows are only ever added to both.</summary>
public readonly record struct StockMark(long Movement, long Document);

/// <summary>What this till sold, took back or received after a shelf was counted. Only rows newer than the count are read.</summary>
internal static class StockMoves
{
    public static StockMark Now(SqliteConnection db) =>
        db.First(
            $"""
            SELECT (SELECT coalesce(max(rowid), 0) FROM stock_movement), (SELECT coalesce(max(rowid), 0) FROM stock_document)
            """,
            r => new StockMark(r.GetInt64(0), r.GetInt64(1))
        );

    public static List<(Guid ProductId, string Name, string Reason)> Since(
        SqliteConnection db,
        RegisterFile register,
        IReadOnlyDictionary<Guid, StockMark> since
    )
    {
        if (since.Count == 0)
            return [];
        var (movement, document) = (since.Values.Min(m => m.Movement), since.Values.Min(m => m.Document));
        return
        [
            .. db.Query(
                    $"""
                    SELECT moved.product_id, coalesce(p.name, moved.product_id), moved.reason, moved.at FROM (
                      SELECT product_id, reason, rowid AS at FROM stock_movement
                      WHERE rowid > {movement} AND org_id = {register.OrgId} AND device_id = {register.DeviceId}
                      UNION ALL
                      SELECT item.value ->> 'productId', d.kind, d.rowid
                      FROM stock_document d, json_each(d.payload, '$.lines') item
                      WHERE d.rowid > {document} AND d.org_id = {register.OrgId} AND d.device_id = {register.DeviceId}
                        AND d.kind = 'receipt'
                    ) moved LEFT JOIN product_lookup p ON p.org_id = {register.OrgId} AND p.product_id = moved.product_id
                    """,
                    r => (ProductId: r.Id(0), Name: r.GetString(1), Reason: r.GetString(2), At: r.GetInt64(3))
                )
                .Where(m =>
                    since.TryGetValue(m.ProductId, out var mark) && m.At > (m.Reason == "receipt" ? mark.Document : mark.Movement)
                )
                .Select(m => (m.ProductId, m.Name, m.Reason)),
        ];
    }

    /// <summary>Run inside the transaction that keeps the count, so no sale can slip in between.</summary>
    public static void Refuse(SqliteConnection db, RegisterFile register, IReadOnlyDictionary<Guid, StockMark> since)
    {
        if (Since(db, register, since) is not [var (_, name, reason), ..])
            return;
        var what = reason switch
        {
            "sale" => "sold",
            "return" => "returned",
            _ => "received",
        };
        throw new RuleException("COUNT_STALE", $"{name} was {what} after you counted it. Count it again.");
    }
}
