using System.Text.Json.Nodes;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Setup;

/// <summary>Opens the demo shop's online store: shelves with stock, categories, pickup and delivery. Only when asked for.</summary>
public sealed class DemoStorefront(CommandRunner commands)
{
    private static readonly (string Name, string[] Skus)[] Categories =
    [
        ("Drinks", ["VOLTIC-1.5", "VOLTIC-500", "SOBOLO-500", "COKE-500", "FANTA-500", "MALTA-330", "KALYPPO"]),
        ("Breakfast", ["MILO-400", "IDEAL-MILK", "COWBELL-400", "SUGAR-1KG", "LIPTON-100", "BREAD-TEA", "BREAD-BUTTER"]),
        ("Cooking", ["RICE-5KG", "RICE-1KG", "GARI-1KG", "FRYTOL-1L", "PALM-OIL-1L", "GINO-400", "MAGGI-CUBE", "SALT-1KG"]),
        ("Fresh food", ["TOMATO", "ONION", "YAM", "PLANTAIN", "TILAPIA", "CHICKEN", "EGGS-30"]),
        ("Home", ["KEY-SOAP", "OMO-900", "PEPSODENT", "T-ROLL-10", "PAMPERS-M"]),
    ];

    public Task OpenAsync(CommandContext context, CancellationToken ct) =>
        commands.RunAsync(
            "storefront.demo",
            context,
            async scope =>
            {
                foreach (var (name, skus) in Categories)
                    await scope.Db.ExecuteAsync(
                        $"""
                        WITH made AS (INSERT INTO category (org_id, name) VALUES ({scope.OrgId}, {name}) RETURNING id)
                        UPDATE product SET category_id = made.id FROM made WHERE org_id = {scope.OrgId} AND sku = ANY({skus})
                        """,
                        ct
                    );
                await scope.Db.ExecuteAsync($"UPDATE product SET online_visible = true WHERE org_id = {scope.OrgId}", ct);
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO stock_movement (org_id, branch_id, product_id, reason, quantity_thousandths)
                    SELECT p.org_id, b.id, p.id, 'adjustment', 40000 FROM product p JOIN branch b ON b.org_id = p.org_id
                    WHERE p.org_id = {scope.OrgId}
                    """,
                    ct
                );
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO branch_fulfilment (org_id, branch_id, delivery, delivery_fee)
                    SELECT org_id, id, true, {20 * Money.Cedi} FROM branch WHERE org_id = {scope.OrgId}
                    """,
                    ct
                );
                return new Outcome<bool>(true, new AuditDetails(new JsonObject { ["categories"] = Categories.Length }));
            },
            ct
        );
}
