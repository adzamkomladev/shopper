using Shopper.Application.Customers;
using Shopper.Domain.Customers;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Setup;

/// <summary>A chop bar that buys on account, a household that collects points, and the shop's points switched on.</summary>
internal static class DemoCustomers
{
    public static async Task AddAsync(CommandScope scope, CancellationToken ct)
    {
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE org SET loyalty_enabled = true, loyalty_earn_bps = 100, loyalty_point_value = 100, loyalty_expiry_days = 365
            WHERE id = {scope.OrgId}
            """,
            ct
        );
        var (chopBar, household) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        CustomerFields[] people =
        [
            new("Esi Quaye", "0244111222", CustomerKinds.Business, "Auntie Esi Chop Bar", "C0098765432"),
            new("Kofi Asare", "0205556677", CustomerKinds.Individual, null, null),
        ];
        await SaleCustomers.InsertAsync(scope, chopBar, people[0], ct);
        await SaleCustomers.InsertAsync(scope, household, people[1], ct);
        await scope.Db.ExecuteAsync(
            $"UPDATE customer SET credit_limit = 20000000, kyc_verified_at = now() WHERE org_id = {scope.OrgId} AND id = {chopBar}",
            ct
        );
    }
}
