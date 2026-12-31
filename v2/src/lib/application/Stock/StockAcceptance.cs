using System.Text.Json;
using Shopper.Application.Access;
using Shopper.Application.Ledger;
using Shopper.Application.Registers;
using Shopper.Application.Sales;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Audit;
using Shopper.Domain.Ledger;
using Shopper.Domain.Stock;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Stock;

public sealed class StockAcceptance(CommandRunner commands)
{
    public Task<AcceptedStock> AcceptAsync(RegisterScope register, StockUpload upload, string version, CancellationToken ct)
    {
        var document = StockDocument.Decode(upload.Document);
        var payload = JsonSerializer.SerializeToNode(document, DomainJson.Default.StockDocument)!.AsObject();
        var hash = CanonicalJson.Hash(payload);
        var time = document.CountedAt ?? document.ReceivedAt!.Value;
        var now = IsoTime.Truncate(DateTimeOffset.UtcNow);
        return commands.RunAsync(
            $"stock.{document.Kind}.accept",
            register.Context(version),
            async scope =>
            {
                var saved = await scope.Db.FirstAsync(
                    $"""
                    SELECT device_id, content_hash, occurred_at, skipped_product_ids FROM stock_document
                    WHERE org_id = {scope.OrgId} AND id = {document.Id}
                    """,
                    r => new
                    {
                        Device = r.Maybe<Guid>(0),
                        Hash = r.GetString(1),
                        At = r.Time(2),
                        Skipped = r.GetFieldValue<Guid[]>(3),
                    },
                    ct
                );
                var at = saved?.At ?? (time < now ? time : now);
                var session = await CashierSessions.RequireAsync(
                    scope,
                    register,
                    (register.OrgId, document.SessionId),
                    upload.Proof,
                    Permissions.WriteStock,
                    at,
                    ct
                );
                if (session.UserId != document.ActorId || at < session.IssuedAt)
                    throw new RuleException("INVALID_SESSION", "This count or receipt does not match the cashier's sign-in.");
                if (saved is not null)
                {
                    if (saved.Device != register.DeviceId || saved.Hash != hash)
                        throw new RuleException("CONFLICT", "This stock document was already recorded with different details.");
                    var moves = await scope.Db.QueryAsync(
                        $"SELECT product_id, quantity_thousandths FROM stock_movement WHERE org_id = {scope.OrgId} AND document_id = {document.Id}",
                        r => (r.GetGuid(0), r.GetInt64(1)),
                        ct
                    );
                    var previous = new StockChanges(moves.ToDictionary(), saved.Skipped);
                    return new Outcome<AcceptedStock>(previous.Describe(document, at), null);
                }

                if (
                    !await Grants.HoldsAsync(
                        scope.Db,
                        register.OrgId,
                        session.UserId,
                        Permissions.WriteStock,
                        register.BranchId,
                        at,
                        ct,
                        tillOnly: true
                    )
                )
                    throw new RuleException("FORBIDDEN", "This cashier may not change stock on this till.");

                var changes = await StockChanges.CalculateAsync(scope, register.BranchId, document, at, upload.Restored, ct);
                var deltas = changes.Deltas;
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO stock_document (id, org_id, branch_id, device_id, actor_id, kind, occurred_at, content_hash, payload, skipped_product_ids)
                    VALUES ({document.Id}, {scope.OrgId}, {register.BranchId}, {register.DeviceId}, {session.UserId}, {document.Kind},
                      {at}, {hash}, {payload}, {changes.Skipped})
                    """,
                    ct
                );
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO stock_movement (org_id, branch_id, document_id, product_id, reason, quantity_thousandths, occurred_at)
                    SELECT {scope.OrgId}, {register.BranchId}, {document.Id}, product, {document.Kind}, delta, {at}
                    FROM unnest({deltas.Keys.ToArray()}, {deltas.Values.ToArray()}) AS line(product, delta) WHERE delta <> 0
                    """,
                    ct
                );
                if (document.Kind == StockDocument.Count)
                    await PostCountAsync(scope, register.BranchId, document.Id, at, deltas, ct);
                await StockAlerts.RefreshAsync(scope, register.BranchId, deltas.Keys, ct);
                var result = changes.Describe(document, at);
                var audit = new AuditDetails(
                    JsonSerializer.SerializeToNode(result, ContractsJson.Default.AcceptedStock)!.AsObject()
                )
                {
                    Entity = "stock_document",
                    EntityId = document.Id,
                };
                return new Outcome<AcceptedStock>(result, audit);
            },
            ct
        );
    }

    // A till receipt has no cost. A count values each difference at that branch's last costed receipt.
    private static async Task PostCountAsync(
        CommandScope scope,
        Guid branch,
        Guid id,
        DateTimeOffset at,
        Dictionary<Guid, long> deltas,
        CancellationToken ct
    )
    {
        var costs = await DocumentRecords.UnitCostsAsync(scope, branch, deltas.Keys, ct);
        long value;
        try
        {
            value = Money.Sum(costs.Select(cost => Money.LineTotal(cost.Value, deltas[cost.Key])));
        }
        catch (OverflowException)
        {
            throw new RuleException("AMOUNT_INVALID", "This count is too large to value. Check the quantities and count again.");
        }
        await Journal.PostAsync(
            scope,
            new JournalEntry("stock", id, at, branch, "Stock count at the till"),
            [new(Accounts.Inventory, value), new("shrinkage", -value)],
            ct
        );
    }
}
