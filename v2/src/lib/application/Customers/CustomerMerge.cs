using System.Text.Json.Nodes;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

internal static class CustomerMerge
{
    internal static async Task ApplyAsync(CommandScope scope, Guid duplicate, string phone, string name, CancellationToken ct)
    {
        var org = scope.OrgId;
        var db = scope.Db;
        var matches = await db.QueryAsync(
            $"""
            SELECT id FROM customer WHERE org_id={org} AND id<>{duplicate} AND phone={CustomerFields.NormalPhone(phone)}
              AND name={name} AND archived_at IS NULL AND merged_into_id IS NULL LIMIT 2 FOR UPDATE
            """,
            r => r.GetGuid(0),
            ct
        );
        if (matches.Count == 0)
            throw new RuleException("MALFORMED", "Enter the name and phone of a different active customer in this shop.");
        if (matches.Count > 1)
            throw new RuleException("MALFORMED", "Several customers match. Check and correct their details before merging.");
        var recipient = matches[0];
        var (customer, account) = await CustomerReader.AccountAsync(db, org, duplicate, ct, hold: true);
        if (customer.ArchivedAt is not null || customer.MergedIntoId is not null)
            throw new RuleException("MERGED", "This customer is no longer active.");
        if (
            await db.FirstAsync(
                $"""
                SELECT true FROM account_hold WHERE org_id={org} AND customer_id={duplicate}
                  AND status='held' AND created_at>now()-interval '1 hour' LIMIT 1
                """,
                r => r.GetBoolean(0),
                ct
            )
        )
            throw new RuleException("HOLDS_OPEN", "Finish the open payment on this customer before merging.");
        // As in v1 these equal and opposite transfers only change the customer attribution.
        // The shop's receivables and points liability have already been posted.
        if (account.Balance != 0)
            await TransferCreditAsync(scope, duplicate, recipient, account.Balance, ct);
        if (account.Points != 0)
            await db.ExecuteAsync(
                $"""
                INSERT INTO loyalty_entry(org_id,customer_id,reason,points,actor_id,occurred_at) VALUES
                  ({org},{duplicate},'transfer',{checked(-account.Points)},{scope.Context.ActorId},now()),
                  ({org},{recipient},'transfer',{account.Points},{scope.Context.ActorId},now())
                """,
                ct
            );
        await db.ExecuteAsync(
            $"""
            UPDATE account_hold SET status='released',released_by_merge=true,updated_at=now()
            WHERE org_id={org} AND customer_id={duplicate} AND status='held'
            """,
            ct
        );
        var expired = await db.QueryAsync(
            $"""
            UPDATE kyc_case SET status='expired',otp_digest=NULL,updated_at=now() WHERE org_id={org} AND customer_id={duplicate}
              AND status IN ('otp_sent','id_needed','review') RETURNING id
            """,
            r => r.GetGuid(0),
            ct
        );
        foreach (var id in expired)
            if (await scope.OwnedAsync(id.ToString(), "kyc", ct) == "waiting")
                scope.Stage(new CaseMoved(org, "kyc", id, id.ToString(), true));
        var retired = await db.FirstAsync(
            $"""
            UPDATE customer SET archived_at=now(),merged_into_id={recipient},version=version+1,updated_at=now()
            WHERE org_id={org} AND id={duplicate}
            RETURNING id, org_id, name, phone, kind, business_name, tin, version, archived_at, merged_into_id
            """,
            CustomerReader.Read,
            ct
        );
        await SaleCustomers.PublishAsync(scope, retired!, ct);
        await AccountWakes.OneAsync(scope, recipient, ct);
        await AccountWakes.OneAsync(scope, duplicate, ct);
        await scope.AuditAsync(
            "customer.merge",
            new AuditDetails(
                new JsonObject
                {
                    ["winnerId"] = recipient.ToString(),
                    ["loserId"] = duplicate.ToString(),
                    ["balance"] = account.Balance,
                    ["points"] = account.Points,
                }
            )
            {
                Entity = "customer",
                EntityId = recipient,
            },
            ct
        );
    }

    private static async Task TransferCreditAsync(
        CommandScope scope,
        Guid duplicate,
        Guid recipient,
        long balance,
        CancellationToken ct
    )
    {
        // Payments cover principal first. A transfer of interest must neither earn interest nor mark a new month as charged.
        var accrued = await scope.Db.FirstAsync(
            $"""
            SELECT coalesce(sum(amount),0)::bigint FROM credit_entry WHERE org_id={scope.OrgId} AND customer_id={duplicate}
              AND (kind='interest' OR (kind='transfer' AND reason={CreditLine.CarriedInterest}))
            """,
            r => r.GetInt64(0),
            ct
        );
        var interest = Math.Clamp(accrued, 0, Math.Max(0, balance));
        await PairAsync(Money.Subtract(balance, interest), null);
        await PairAsync(interest, CreditLine.CarriedInterest);

        async Task PairAsync(long amount, string? reason)
        {
            if (amount == 0)
                return;
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO credit_entry(org_id,customer_id,kind,amount,reason,actor_id,occurred_at) VALUES
                  ({scope.OrgId},{duplicate},'transfer',{Money.Subtract(0, amount)},{reason},{scope.Context.ActorId},now()),
                  ({scope.OrgId},{recipient},'transfer',{amount},{reason},{scope.Context.ActorId},now())
                """,
                ct
            );
        }
    }
}
