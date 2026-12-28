using System.Text.Json.Nodes;
using Shopper.Application.Access;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

public sealed class CreditLimits(CommandRunner commands)
{
    /// <summary>
    /// Sets how much a customer may owe. Lending needs their identity checked once: someone who may approve identities
    /// says they saw the Ghana Card, and that is on record with their name.
    /// </summary>
    // shortcut: v1 also files a KYC case with photographs; bring it over when a shop must prove what it saw.
    public Task<long> SetAsync(CommandContext context, Guid customerId, long limit, bool sawIdentity, CancellationToken ct) =>
        commands.RunAsync(
            "customer.limit.set",
            context,
            async scope =>
            {
                if (limit is < 0 or > Money.Max || limit % Money.Pesewa != 0)
                    throw new RuleException("LIMIT_INVALID", "Enter a limit of zero or more, down to the pesewa.");
                var (customer, account) = await CustomerReader.AccountAsync(scope.Db, scope.OrgId, customerId, ct, hold: true);
                if (customer.ArchivedAt is not null)
                    throw new RuleException("ARCHIVED", $"{customer.Name} is archived.");
                var verified = await scope.Db.FirstAsync(
                    $"SELECT kyc_verified_at IS NOT NULL FROM customer WHERE org_id = {scope.OrgId} AND id = {customerId}",
                    r => r.GetBoolean(0),
                    ct
                );
                var verifying = limit > 0 && !verified;
                if (verifying)
                    await RequireIdentityAsync(scope, sawIdentity, ct);
                await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE customer SET credit_limit = {limit}, updated_at = now(),
                      kyc_verified_at = CASE WHEN {verifying} THEN now() ELSE kyc_verified_at END
                    WHERE org_id = {scope.OrgId} AND id = {customerId}
                    """,
                    ct
                );
                await AccountWakes.ShowAsync(scope, ct);
                var audit = new JsonObject
                {
                    ["id"] = customerId.ToString(),
                    ["before"] = account.Limit,
                    ["after"] = limit,
                    ["identitySeen"] = verifying,
                };
                return new Outcome<long>(
                    limit,
                    new AuditDetails(audit)
                    {
                        Entity = "customer",
                        EntityId = customerId,
                        Before = new JsonObject { ["creditLimit"] = account.Limit },
                        After = new JsonObject { ["creditLimit"] = limit },
                    }
                );
            },
            ct
        );

    private static async Task RequireIdentityAsync(CommandScope scope, bool sawIdentity, CancellationToken ct)
    {
        if (!sawIdentity)
            throw new RuleException("NOT_VERIFIED", "Check the customer's Ghana Card first, then confirm that you did.");
        var actor = scope.Context.ActorId!.Value;
        if (!await Grants.HoldsAsync(scope.Db, scope.OrgId, actor, Permissions.ApproveIdentity, null, DateTimeOffset.UtcNow, ct))
            throw new RuleException("FORBIDDEN", "Someone who may approve identities must set this customer's first limit.");
    }
}
