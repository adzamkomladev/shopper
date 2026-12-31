using Shopper.Application.Changes;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

/// <summary>
/// Asks for a customer's account to be looked at again once the command commits: interest falls due and points lapse by
/// date, and each entry or change of settings can move that date.
/// </summary>
internal static class AccountWakes
{
    public static async Task OneAsync(CommandScope scope, Guid customerId, CancellationToken ct)
    {
        await ShowAsync(scope, ct);
        var dated = await scope.Db.FirstAsync(
            $"SELECT credit_interest_bps > 0 OR (loyalty_enabled AND loyalty_expiry_days > 0) FROM org WHERE id = {scope.OrgId}",
            r => r.GetBoolean(0),
            ct
        );
        if (dated)
            scope.Stage(new AccountDue(scope.OrgId, customerId));
    }

    /// <summary>Tells every open screen of the shop that a customer or an account moved.</summary>
    public static async Task ShowAsync(CommandScope scope, CancellationToken ct)
    {
        foreach (var storeId in await ChangeFeed.AffectedStoresAsync(scope, null, ct))
            scope.Announce(storeId, Topics.Customers, 0);
    }

    /// <summary>After a change of settings: every customer with something on either ledger.</summary>
    public static async Task EveryoneAsync(CommandScope scope, CancellationToken ct)
    {
        var customers = await scope.Db.QueryAsync(
            $"""
            SELECT id FROM customer c WHERE c.org_id = {scope.OrgId} AND c.archived_at IS NULL
              AND (EXISTS (SELECT 1 FROM credit_entry e WHERE e.org_id = c.org_id AND e.customer_id = c.id)
                OR EXISTS (SELECT 1 FROM loyalty_entry e WHERE e.org_id = c.org_id AND e.customer_id = c.id))
            """,
            r => r.GetGuid(0),
            ct
        );
        foreach (var id in customers)
            await OneAsync(scope, id, ct);
    }
}
