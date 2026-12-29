using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Stock;

namespace Shopper.Desktop.Stock;

public sealed record QueuedStock(Guid Id, string Kind, DateTimeOffset CreatedAt, string Status, string? Code, string? Reason);

/// <summary>Receipts and counts are queued locally. The box values a count against the movements it knows at the count time.</summary>
public sealed class StockDesk(RegisterFile register, LocalStore store, LocalCommands commands, TillClock clock)
{
    public Task<Guid> CountAsync(Cashier cashier, IReadOnlyList<(Guid ProductId, long Counted)> lines) =>
        QueueAsync(
            cashier,
            StockDocument.Count,
            [.. lines.Select(l => new StockLine(l.ProductId, CountedThousandths: l.Counted))]
        );

    public Task<Guid> ReceiveAsync(
        Cashier cashier,
        IReadOnlyList<(Guid ProductId, long Quantity)> lines,
        string? supplier = null,
        string? reference = null
    ) =>
        QueueAsync(
            cashier,
            StockDocument.Receipt,
            [.. lines.Select(l => new StockLine(l.ProductId, QuantityThousandths: l.Quantity))],
            supplier,
            reference
        );

    public Task<List<QueuedStock>> ListAsync(Cashier cashier)
    {
        cashier.Require(Permissions.ReadStock, clock.Read().Server);
        return store.ReadAsync(db =>
        {
            var blockedSale = db.First(
                $"""
                SELECT blocked_reason FROM outbox WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
                  AND blocked_reason IS NOT NULL ORDER BY local_seq LIMIT 1
                """,
                r => r.GetString(0).Split(':', 2)[0]
            );
            return db.Query(
                $"""
                SELECT id, kind, created_at,
                  CASE WHEN accepted_at IS NOT NULL THEN 'sent' WHEN blocked_code IS NOT NULL THEN 'rejected' ELSE 'queued' END,
                  blocked_code, blocked_reason,
                  CASE WHEN accepted_at IS NOT NULL THEN (
                    SELECT group_concat(coalesce(p.sku, item.value), ', ')
                    FROM json_each(d.result, '$.skippedProductIds') item
                    LEFT JOIN product_lookup p ON p.org_id = d.org_id AND p.product_id = item.value
                  ) END AS skipped
                FROM stock_document d WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
                ORDER BY skipped IS NOT NULL DESC, rowid DESC LIMIT 100
                """,
                r =>
                {
                    var row = new QueuedStock(r.Id(0), r.GetString(1), r.Time(2), r.GetString(3), r.Text(4), r.Text(5));
                    if (r.Text(6) is { } skipped)
                        return row with
                        {
                            Status = "review",
                            Code = "SUPERSEDED",
                            Reason = $"Review these items skipped after the restore because a newer count exists. {skipped}",
                        };
                    if (row.Status != "queued" || blockedSale is null)
                        return row;
                    return row with
                    {
                        Code = "SALE_BLOCKED",
                        Reason = $"A refused sale ({blockedSale}) is holding up stock uploads. Ask a manager to review it.",
                    };
                }
            );
        });
    }

    private Task<Guid> QueueAsync(
        Cashier cashier,
        string kind,
        List<StockLine> lines,
        string? supplier = null,
        string? reference = null
    )
    {
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.WriteStock, server);
        var document = new StockDocument(
            1,
            Guid.CreateVersion7(),
            cashier.UserId,
            cashier.Session.Id,
            kind,
            lines,
            kind == StockDocument.Count ? at : null,
            kind == StockDocument.Receipt ? at : null,
            supplier?.Trim(),
            reference?.Trim()
        );
        document.Validate();
        return commands.RunAsync("stock.document.queue", cashier.Actor(device), db =>
        {
            HostSessions.Keep(db, register, cashier.Session);
            db.Execute(
                $"""
                INSERT INTO stock_document (id, org_id, device_id, kind, payload, session_id, created_at)
                VALUES ({document.Id}, {register.OrgId}, {register.DeviceId}, {kind},
                  {JsonSerializer.Serialize(document, DomainJson.Default.StockDocument)}, {document.SessionId}, {at})
                """
            );
            var payload = new JsonObject
            {
                ["documentId"] = document.Id.ToString(),
                ["kind"] = kind,
                ["lines"] = lines.Count,
            };
            return (document.Id, new LocalAudit(payload, "stock_document", document.Id));
        });
    }
}
