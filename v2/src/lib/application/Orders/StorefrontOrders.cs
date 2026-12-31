using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Changes;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

public sealed record ExistingOrder(Guid Id, bool Ended);

/// <summary>A guest places an order at one branch: unpaid, priced here, with its stock held while they pay.</summary>
public sealed class StorefrontOrders(CommandRunner commands)
{
    /// <summary>How long an unpaid order keeps its stock.</summary>
    private static readonly TimeSpan TimeToPay = TimeSpan.FromMinutes(30);

    /// <summary>The same key returns the order it already placed, so a lost answer can be asked for again.</summary>
    public Task<Guid> PlaceAsync(
        CommandContext context,
        Guid branch,
        ShopBasket basket,
        OrderRequest request,
        CancellationToken ct,
        Guid? account = null
    ) =>
        commands.RunAsync(
            "order.place",
            context,
            async scope =>
            {
                var placed = await ExistingAsync(scope.Db, scope.OrgId, request.Key, ct);
                if (placed is not null)
                {
                    if (placed.Ended && basket.Key == request.Key)
                        throw new RuleException("ORDER_ENDED", "That order ended. Reopen checkout to try again.");
                    return new Outcome<Guid>(placed.Id, null);
                }
                if (basket.Key != request.Key)
                    throw new RuleException("BASKET_CHANGED", "Your basket changed since this page opened. Check it again.");
                var now = DateTimeOffset.UtcNow;
                var asked = request.Checked();
                var slot = await SlotAsync(scope, branch, asked, now, ct);
                var quote = await StorefrontQuote.ReadAsync(scope.Db, scope.OrgId, branch, basket.Items, now, ct);
                if (!quote.Ready)
                    throw new RuleException("STOCK_SHORT", "Something in your basket is no longer available. Check it again.");
                var total = asked.Delivered ? quote.DeliveredTotal : quote.Total;
                if (total != asked.Total)
                    throw new RuleException(
                        "PRICE_CHANGED",
                        $"Prices changed. The total is now {Money.Format(total)}. Place the order again if you agree."
                    );
                var id = await InsertAsync(scope, branch, Digest(request.Key), account, asked, slot, quote, now, ct);
                await StockHolds.ReserveAsync(scope, id, ct);
                var payload = new JsonObject
                {
                    ["id"] = id.ToString(),
                    ["branchId"] = branch.ToString(),
                    ["fulfilment"] = asked.Fulfilment,
                    ["slotStart"] = IsoTime.Format(slot.Start),
                    ["gross"] = total,
                    ["lines"] = basket.Items.Count,
                };
                return new Outcome<Guid>(id, new AuditDetails(payload) { Entity = "online_order", EntityId = id });
            },
            ct
        );

    public static Task<ExistingOrder?> ExistingAsync(NpgsqlConnection db, Guid org, Guid key, CancellationToken ct) =>
        db.FirstAsync(
            $"""
            SELECT id,status IN ('expired','cancelled') OR (status='placed' AND hold_expires_at<=now())
            FROM online_order WHERE org_id={org} AND view_token_digest={Digest(key)}
            """,
            r => new ExistingOrder(r.GetGuid(0), r.GetBoolean(1)),
            ct
        );

    /// <summary>The order for whoever holds its key. An id alone finds nothing.</summary>
    public static Task<OrderView?> ReadAsync(NpgsqlConnection db, Guid orgId, Guid id, Guid key, CancellationToken ct) =>
        OrderView.ReadAsync(db, orgId, id, Digest(key), ct);

    /// <summary>Written as v1 wrote it, so links to v1's orders still open.</summary>
    internal static string Digest(Guid key) => CanonicalJson.Sha256(key.ToString());

    private static async Task<OrderSlot> SlotAsync(
        CommandScope scope,
        Guid branch,
        OrderRequest asked,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var choices = await StorefrontSlots.ReadAsync(scope.Db, scope.OrgId, branch, now, ct);
        if (!(asked.Delivered ? choices.Delivery : choices.Pickup))
            throw new RuleException(
                "CLOSED",
                asked.Delivered ? "This branch does not deliver. Choose pickup." : "This branch does not take pickup orders."
            );
        if (choices.Paused)
            throw new RuleException("PAUSED", "Online ordering is paused at this branch. Try again in a few minutes.");
        return choices.Slots.FirstOrDefault(s => s.Start == asked.Slot && s.Open)
            ?? throw new RuleException("SLOT_GONE", "That time is no longer open. Pick another.");
    }

    private static async Task<Guid> InsertAsync(
        CommandScope scope,
        Guid branch,
        string digest,
        Guid? account,
        OrderRequest asked,
        OrderSlot slot,
        StoreQuote quote,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var id = Guid.CreateVersion7();
        var store = await scope.Db.FirstAsync(
            $"SELECT store_id FROM branch WHERE org_id = {scope.OrgId} AND id = {branch}",
            r => r.GetGuid(0),
            ct
        );
        var number = await ChangeFeed.AllocateAsync(scope, store, 1, ct);
        var delivery = asked.Delivered ? quote.Delivery : null;
        TaxSnapshot[] taxes = [.. quote.Sold.Select(l => l.Tax), .. delivery is null ? [] : (TaxSnapshot[])[delivery]];
        var totals = SaleTotals.Of(taxes);
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO online_order (id, org_id, store_id, branch_id, inbox_cursor, fulfilment, slot_start, slot_end,
              delivery_address, customer_name, customer_phone, email, view_token_digest, base, vat, nhil, getfund, covid, gross,
              hold_expires_at, placed_at, shop_account_id)
            VALUES ({id}, {scope.OrgId}, {store}, {branch}, {number}, {asked.Fulfilment}, {slot.Start}, {slot.End},
              {asked.Address?.ToJson()}, {asked.Name}, {asked.Phone}, {asked.Email}, {digest}, {totals.Base}, {totals.Vat},
              {totals.Nhil}, {totals.Getfund}, {totals.Covid}, {totals.Gross}, {now + TimeToPay}, {now}, {account})
            """,
            ct
        );
        await scope.Db.ExecuteAsync(
            $"INSERT INTO online_order_event (org_id, order_id, status, at) VALUES ({scope.OrgId}, {id}, 'placed', {now})",
            ct
        );
        var position = 0;
        foreach (var line in quote.Sold)
        {
            var payload = Payload(line.Name, line.Tax);
            payload["sku"] = line.Sku;
            payload["baseUnit"] = line.BaseUnit;
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO online_order_line (org_id, order_id, position, kind, product_id, price_id, quantity_thousandths, gross, payload)
                VALUES ({scope.OrgId}, {id}, {++position}, 'product', {line.ProductId}, {line.PriceId},
                  {(int)line.Tax.QuantityThousandths}, {line.Tax.Gross}, {payload})
                """,
                ct
            );
        }
        if (delivery is not null)
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO online_order_line (org_id, order_id, position, kind, quantity_thousandths, gross, payload)
                VALUES ({scope.OrgId}, {id}, {++position}, 'delivery', 1000, {delivery.Gross}, {Payload("Delivery", delivery)})
                """,
                ct
            );
        return id;
    }

    private static JsonObject Payload(string name, TaxSnapshot tax) =>
        new() { ["name"] = name, ["tax"] = JsonSerializer.SerializeToNode(tax, DomainJson.Default.TaxSnapshot) };
}
