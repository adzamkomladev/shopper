using Shopper.Domain;

namespace Shopper.Persistence.Commands;

/// <summary>A signup has its own chain and run records before there is an organization to own either.</summary>
public enum CommandTable
{
    Audit,
    Run,
    Step,
    RegistrationAudit,
    RegistrationRun,
    RegistrationStep,
}

public static class WorkflowOwnership
{
    public static string Price(Guid id) => $"price-{id}";

    public static string Settlement(Guid org, DateOnly day, Guid request) => $"settlement-{org}-{day:yyyy-MM-dd}-{request}";

    /// <summary>
    /// The first message claims the key. One that starts or steers a run v1 owns is refused; one that only reports what
    /// already happened is dropped, so the money it follows is kept.
    /// </summary>
    /// <returns>False when the job must not be queued.</returns>
    internal static async Task<bool> ReserveAsync(this CommandScope scope, Job job, CancellationToken ct)
    {
        var (key, kind) = job switch
        {
            OrderMoved order => (order.OrderId.ToString(), "online-order"),
            ApprovalMoved approval => (approval.Id.ToString(), "approval"),
            AccountDue account => (account.CustomerId.ToString(), "customer-account"),
            MomoMoved payment => (payment.Reference, "momo-payment"),
            MomoRefundMoved refund => (refund.Id.ToString(), "momo-refund"),
            PriceScheduled price => (Price(price.PriceId), "price.window"),
            SettlementRequested request => (Settlement(scope.OrgId, request.Day, request.RequestId), "settlement"),
            _ => (null, null),
        };
        if (key is null)
            return true;
        // v1 reuses a customer's finished run, so the next entry may carry it on here.
        if (job is AccountDue)
            await scope.Db.ExecuteAsync(
                $"""
                UPDATE {scope.Runs} SET engine='runwick', current_step='start', status='waiting', updated_at=now()
                WHERE org_id={scope.OrgId} AND instance_id={key} AND type={kind} AND engine IS NULL AND status='completed'
                """,
                ct
            );
        var reports = job is AccountDue or MomoMoved { Message.Kind: MomoMessage.Settled } or MomoRefundMoved { Settled: true };
        if (reports && await scope.LegacyAsync(key, kind!, ct))
            return false;
        await scope.ClaimAsync(
            key,
            kind!,
            ct,
            job is SettlementRequested ? "running" : "waiting",
            job is ApprovalMoved ? "requested" : "start"
        );
        return true;
    }

    /// <summary>v1 never named its engine.</summary>
    private static Task<bool> LegacyAsync(this CommandScope scope, string key, string kind, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"""
            SELECT true FROM {scope.Runs} WHERE org_id={scope.OrgId} AND instance_id={key} AND type={kind} AND engine IS NULL
            """,
            r => r.GetBoolean(0),
            ct
        );

    /// <summary>Claim a new business key in the same transaction that queues the first job.</summary>
    public static async Task<bool> ClaimAsync(
        this CommandScope scope,
        string key,
        string kind,
        CancellationToken ct,
        string status = "waiting",
        string step = "start"
    )
    {
        if (
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO {scope.Runs} (org_id,instance_id,business_key,type,current_step,status,engine)
                VALUES ({scope.OrgId},{key},{key},{kind},{step},{status},'runwick')
                ON CONFLICT (org_id,instance_id) DO NOTHING
                """,
                ct
            ) == 1
        )
            return true;
        if (await scope.OwnedAsync(key, kind, ct) is null)
            throw new RuleException("workflow_exists", "A different workflow already owns this operation.");
        return false;
    }

    public static Task<string?> OwnedAsync(this CommandScope scope, string key, string kind, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"""
            SELECT status FROM {scope.Runs} WHERE org_id={scope.OrgId} AND instance_id={key} AND type={kind} AND engine='runwick'
            """,
            r => r.GetString(0),
            ct
        );
}

public sealed record CaseMoved(Guid OrgId, string Kind, Guid Id, string Key, bool Wake) : Job(OrgId);
