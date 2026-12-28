using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Application.Changes;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Catalogue;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Catalogue;

/// <summary>Price changes. A price is a new version, never an edit, so every past sale keeps the price it was made at.</summary>
public sealed class Prices(CommandRunner commands)
{
    /// <summary>
    /// Sets a price for the shop, or for the branch in <paramref name="context"/>. A future start is allowed: tills
    /// already hold it and switch by the clock, and a workflow tells open screens when it begins.
    /// </summary>
    public Task<SetPriceResponse> SetAsync(CommandContext context, Guid productId, SetPriceRequest request, CancellationToken ct)
    {
        if (PriceRules.Refuse(request) is { } refusal)
            throw new RuleException("PRICE_INVALID", refusal);
        var branchId = request.ThisBranchOnly ? context.BranchId : null;
        return commands.RunAsync(
            "price.set",
            context with
            {
                Reason = request.Reason.Trim(),
            },
            async scope =>
            {
                var refs = await CatalogueReader.ReferencesAsync(scope.Db, scope.OrgId, [productId], ct);
                if (refs.Products.GetValueOrDefault(productId) is not { ArchivedAt: null })
                    throw new RuleException("PRODUCT_UNKNOWN", "This product is no longer in the catalogue.");
                var now = IsoTime.Truncate(DateTimeOffset.UtcNow);
                var from = request.ValidFrom is { } later && later > now ? IsoTime.Truncate(later) : now;
                var before = refs.PriceAt(productId, branchId ?? Guid.Empty, from);
                var price = new Price(Guid.CreateVersion7(), scope.OrgId, productId, branchId, request.Amount, from, null);
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO price (id, org_id, product_id, branch_id, amount, valid_from, reason)
                    VALUES ({price.Id}, {price.OrgId}, {price.ProductId}, {price.BranchId}, {price.Amount}, {price.ValidFrom},
                      {scope.Context.Reason})
                    """,
                    ct
                );
                var stores = await ChangeFeed.AffectedStoresAsync(scope, branchId, ct);
                await ChangeFeed.RecordAsync(scope, [FeedRow.Of(price)], stores, ct);
                if (from > now)
                    await scope.Jobs.StartPriceWindowAsync(scope.OrgId, price.Id, from, scope.Transaction, ct);
                return new Outcome<SetPriceResponse>(
                    new SetPriceResponse(price, before?.Amount),
                    new AuditDetails(new JsonObject { ["productId"] = productId.ToString(), ["priceId"] = price.Id.ToString() })
                    {
                        // Filed under the product, so its history answers who changed the price.
                        Entity = "product",
                        EntityId = productId,
                        Before = before is null ? null : View(before),
                        After = View(price),
                    }
                );
            },
            ct
        );
    }

    /// <summary>A scheduled price has started: takes a feed number so every screen of its stores re-reads. A workflow step.</summary>
    public Task<JsonObject> BeginAsync(CommandContext context, Guid priceId, Checkpoint checkpoint, CancellationToken ct) =>
        commands.RunStepAsync(
            "price.publish",
            context,
            checkpoint,
            async scope =>
            {
                var branchId = await scope.Db.FirstAsync(
                    $"SELECT branch_id FROM price WHERE org_id = {scope.OrgId} AND id = {priceId}",
                    r => r.Maybe<Guid>(0),
                    ct
                );
                var stores = await ChangeFeed.AffectedStoresAsync(scope, branchId, ct);
                foreach (var storeId in stores.OrderBy(id => id.ToString(), StringComparer.Ordinal))
                    scope.Announce(storeId, Topics.Catalogue, await ChangeFeed.AllocateAsync(scope, storeId, 1, ct));
                var output = new JsonObject { ["priceId"] = priceId.ToString(), ["stores"] = stores.Count };
                var audit = new AuditDetails(
                    new JsonObject
                    {
                        ["priceId"] = priceId.ToString(),
                        ["phase"] = "start",
                        ["stores"] = stores.Count,
                    }
                )
                {
                    Entity = "price",
                    EntityId = priceId,
                };
                return new Outcome<JsonObject>(output, audit);
            },
            ct
        );

    private static JsonNode View(Price price)
    {
        var view = JsonSerializer.SerializeToNode(price, DomainJson.Default.Price)!.AsObject();
        view.Remove("orgId");
        return view;
    }
}
