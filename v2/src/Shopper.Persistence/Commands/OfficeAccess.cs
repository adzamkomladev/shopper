using Shopper.Domain;

namespace Shopper.Persistence.Commands;

/// <summary>The shop can keep trading and settle its subscription while office changes are suspended.</summary>
public static class OfficeAccess
{
    internal static async Task CheckAsync(CommandScope scope, string name, CancellationToken ct)
    {
        if (
            name
            is "customer.limit.set"
                or "customer.archive"
                or "customer.unarchive"
                or "loyalty.settings.set"
                or "statement.settings.set"
                or "statement.link"
        )
        {
            if (
                await scope.Db.FirstAsync(
                    $"""
                    SELECT true FROM member m JOIN member_branch b ON b.org_id=m.org_id AND b.member_id=m.id
                    WHERE m.org_id={scope.OrgId} AND m.user_id={scope.Context.ActorId} LIMIT 1
                    """,
                    r => r.GetBoolean(0),
                    ct
                )
            )
                throw new RuleException("FORBIDDEN", "Only someone with access to every branch can change this setting.");
            await RequireAsync(scope, ct);
            return;
        }
        if (
            name
            is "price.set"
                or "device.enrollment.issue"
                or "customer.create"
                or "customer.update"
                or "store-day.start"
                or "auth.invitation.accept"
        )
            await RequireAsync(scope, ct);
    }

    public static async Task RequireAsync(CommandScope scope, CancellationToken ct)
    {
        if (
            scope.Hosted
            && await scope.Db.FirstAsync(
                $"""
                SELECT true FROM subscription s JOIN org o ON o.id=s.org_id
                WHERE o.id={scope.OrgId} AND o.mode='full' AND s.status='read_only'
                """,
                r => r.GetBoolean(0),
                ct
            )
        )
            throw new RuleException("FORBIDDEN", "Clear the outstanding balance in Billing before making changes.");
    }
}
