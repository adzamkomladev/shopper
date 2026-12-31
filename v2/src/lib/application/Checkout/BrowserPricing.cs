using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Catalogue;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

public sealed class BrowserPricing(CommandRunner commands, NpgsqlDataSource source, string appVersion)
{
    public async Task ApplyAsync(
        Cashier cashier,
        Guid basketId,
        int revision,
        LineAdjustment adjustment,
        Guid? manager,
        string? pin,
        CancellationToken ct
    )
    {
        var context = cashier.Context(appVersion);
        if (manager is { } approver)
        {
            if (adjustment.Permission != Permissions.OverridePrice)
                throw new RuleException("FORBIDDEN", "A manager PIN cannot approve this discount.");
            var quantity = await QuantityAsync(cashier, basketId, revision, adjustment.LineId, ct);
            await ManagerPins.RequireAsync(
                commands,
                source,
                "basket.price.approve",
                context,
                (approver, pin),
                new AuditDetails(
                    new JsonObject { ["lineId"] = adjustment.LineId.ToString(), ["quantityThousandths"] = quantity }
                ),
                ct
            );
        }

        await commands.RunAsync(
            adjustment.Reason is null ? "basket.discount" : "basket.price",
            context with
            {
                ApproverId = manager,
            },
            async scope =>
            {
                await ShiftBook.AuthorizeAsync(scope, cashier, Permissions.Sell, ct);
                if (!await ShiftBook.HoldsAsync(scope.Db, cashier, manager ?? cashier.UserId, adjustment.Permission, ct))
                    throw new RuleException("FORBIDDEN", "This person may not change that amount here.");
                var open = await OpenBasket.ReadAsync(scope.Db, cashier, ct);
                var basket = open.Basket with { Tenders = open.Tenders };
                RequireSame(basket, basketId, revision);
                var refs = await CatalogueReader.ReferencesAsync(
                    scope.Db,
                    scope.OrgId,
                    [.. basket.Lines.Select(l => l.ProductId)],
                    ct
                );
                var at = IsoTime.Truncate(DateTimeOffset.UtcNow);
                var payload = adjustment.Apply(basket.Lines, refs, cashier.Register.BranchId, at, manager);
                var quote = Quoting.Basket(refs, cashier.Register.BranchId, at, basket.Lines);
                if ((open with { Quote = quote }).Overpaid)
                    throw new RuleException("TENDER_ACTIVE", "More than that is already paid. Take a payment off first.");
                await basket.SaveAsync(scope, cashier, ct);
                return new Outcome<bool>(true, basket.Audit(payload));
            },
            ct
        );
    }

    /// <summary>What the manager is looking at. The change checks the revision again, so it is also what they approve.</summary>
    private async Task<long> QuantityAsync(Cashier cashier, Guid basketId, int revision, Guid lineId, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var basket = await Basket.FindAsync(db, cashier, ct) ?? Basket.Empty;
        RequireSame(basket, basketId, revision);
        return basket.Lines.Find(l => l.Id == lineId)?.QuantityThousandths
            ?? throw new RuleException("LINE_UNKNOWN", "That line is no longer in the basket.");
    }

    private static void RequireSame(Basket basket, Guid id, int revision)
    {
        if ((basket.Id, basket.Revision) != (id, revision))
            throw new RuleException("BASKET_CHANGED", "The basket changed. Check the line and try again.");
    }
}
