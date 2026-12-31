using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Customers;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

/// <summary>A basket put aside, as the cashier picks it from a list.</summary>
public sealed record HeldBasket(
    Guid Id,
    string? Name,
    string? Customer,
    int Items,
    string First,
    long Paid,
    DateTimeOffset HeldAt
);

/// <summary>Whose basket it is, and putting one aside while the next person is served.</summary>
public sealed class BrowserCounter(CommandRunner commands, string appVersion)
{
    /// <summary>Puts a customer on the sale, or takes them off when <paramref name="customerId"/> is null.</summary>
    public Task AttachAsync(Cashier cashier, Guid? customerId, CancellationToken ct) =>
        commands.RunAsync(
            "basket.customer",
            cashier.Context(appVersion),
            async scope =>
            {
                var open = await OpenBasket.ReadAsync(scope.Db, cashier, ct);
                if (open.Tenders.Any(OnAccount))
                    throw new RuleException("TENDER_ACTIVE", "Take their account or points payment off first.");
                if (customerId is { } id)
                {
                    var customer = await CustomerReader.RequireAsync(scope.Db, scope.OrgId, id, false, ct);
                    if (customer is not { ArchivedAt: null, MergedIntoId: null })
                        throw new RuleException("ARCHIVED", $"{customer.Name} is archived.");
                }
                var basket = open.Basket with { CustomerId = customerId, Tenders = open.Tenders };
                await basket.SaveAsync(scope, cashier, ct);
                return new Outcome<bool>(true, basket.Audit(new JsonObject { ["customerId"] = customerId?.ToString() }));
            },
            ct
        );

    public Task HoldAsync(Cashier cashier, string? name, CancellationToken ct) =>
        commands.RunAsync(
            "basket.hold",
            cashier.Context(appVersion),
            async scope =>
            {
                var open = await OpenBasket.ReadAsync(scope.Db, cashier, ct);
                if (open.Basket.Lines.Count == 0)
                    throw new RuleException("DRAFT_EMPTY", "There is nothing to hold yet.");
                if (open.Tenders.Any(t => t.Kind == TenderKinds.Momo))
                    throw new RuleException("TENDER_ACTIVE", "A MoMo payment is on this sale. Finish it instead.");
                // What an account payment sets aside lapses within the hour, so a held basket could not spend it later.
                if (open.Tenders.Any(OnAccount))
                    throw new RuleException("TENDER_ACTIVE", "Take the account or points payment off before holding.");
                var label = name?.Trim() is { Length: > 0 } typed ? typed[..Math.Min(60, typed.Length)] : null;
                await (open.Basket with { Tenders = open.Tenders }).SaveAsync(scope, cashier, ct);
                await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE register_basket SET held_at = now(), held_name = {label}
                    WHERE org_id = {scope.OrgId} AND id = {open.Basket.Id}
                    """,
                    ct
                );
                return new Outcome<bool>(true, open.Basket.Audit(new JsonObject { ["name"] = label }));
            },
            ct
        );

    public Task RecallAsync(Cashier cashier, Guid basketId, CancellationToken ct) =>
        commands.RunAsync(
            "basket.recall",
            cashier.Context(appVersion),
            async scope =>
            {
                var open = await Basket.FindAsync(scope.Db, cashier, ct);
                if (open?.Id == basketId)
                    return new Outcome<bool>(true, null);
                if (open is { Lines.Count: > 0 })
                    throw new RuleException("DRAFT_BUSY", "Hold or finish the open sale first.");
                if (open is not null)
                    await scope.Db.ExecuteAsync(
                        $"DELETE FROM register_basket WHERE org_id = {scope.OrgId} AND id = {open.Id}",
                        ct
                    );
                var found = await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE register_basket SET held_at = NULL, held_name = NULL, revision = revision + 1, updated_at = now()
                    WHERE org_id = {scope.OrgId} AND id = {basketId} AND device_id = {cashier.Register.DeviceId}
                      AND cashier_id = {cashier.UserId} AND held_at IS NOT NULL AND sold_at IS NULL
                    """,
                    ct
                );
                return found == 1
                    ? new Outcome<bool>(
                        true,
                        new AuditDetails(new JsonObject { ["basketId"] = basketId.ToString() })
                        {
                            Entity = "basket",
                            EntityId = basketId,
                        }
                    )
                    : throw new RuleException("DRAFT_UNKNOWN", "That sale is no longer held.");
            },
            ct
        );

    public static async Task<List<HeldBasket>> HeldAsync(NpgsqlConnection db, Cashier cashier, CancellationToken ct) =>
        await db.QueryAsync(
            $"""
            SELECT b.id, b.held_name, coalesce(c.business_name, c.name), b.lines::text, b.tenders::text, b.held_at,
              (SELECT p.name FROM product p WHERE p.org_id = b.org_id AND p.id = (b.lines->0->>'productId')::uuid)
            FROM register_basket b LEFT JOIN customer c ON c.org_id = b.org_id AND c.id = b.customer_id
            WHERE b.org_id = {cashier.OrgId} AND b.device_id = {cashier.Register.DeviceId} AND b.cashier_id = {cashier.UserId}
              AND b.sold_at IS NULL AND b.held_at IS NOT NULL ORDER BY b.held_at
            """,
            r => new HeldBasket(
                r.GetGuid(0),
                r.Text(1),
                r.Text(2),
                JsonSerializer.Deserialize(r.GetString(3), BasketJson.Default.ListDraftLine)!.Count,
                r.Text(6) ?? "",
                Money.Sum(JsonSerializer.Deserialize(r.GetString(4), BasketJson.Default.ListSaleTender)!.Select(t => t.Amount)),
                r.Time(5)
            ),
            ct
        );

    private static bool OnAccount(SaleTender tender) => tender.Kind is TenderKinds.Credit or TenderKinds.Loyalty;
}
