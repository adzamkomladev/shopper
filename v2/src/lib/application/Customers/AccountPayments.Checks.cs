using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

public sealed partial class AccountPayments
{
    /// <summary>One MoMo transfer is one payment, however often its id is typed in, and at whichever till.</summary>
    private static async Task RefuseUsedAsync(CommandScope scope, string? reference, CancellationToken ct)
    {
        if (reference is null)
            return;
        var used = await scope.Db.FirstAsync(
            $"""
            SELECT EXISTS (SELECT 1 FROM audit_log WHERE org_id = {scope.OrgId} AND command = {Command}
              AND lower(trim(payload->>'reference')) = lower({reference}))
            """,
            r => r.GetBoolean(0),
            ct
        );
        if (used)
            throw new RuleException("REFERENCE_USED", $"MoMo transaction {reference} was already paid onto an account.");
    }

    /// <summary>
    /// Whose balance falls: a merged customer's payment goes to the one they became, and an archived customer can still pay
    /// what they owe.
    /// </summary>
    private static async Task<Customer> PayerAsync(CommandScope scope, Guid id, CancellationToken ct)
    {
        var named = await CustomerReader.RequireAsync(scope.Db, scope.OrgId, id, true, ct);
        var winner = await CustomerReader.WinnerAsync(scope.Db, named, ct);
        return winner.Id == named.Id ? named : await CustomerReader.RequireAsync(scope.Db, scope.OrgId, winner.Id, true, ct);
    }
}
