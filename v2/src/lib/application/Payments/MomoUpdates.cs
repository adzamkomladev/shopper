using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Payments;

/// <summary>Records what the provider says about a payment, from the workflow that asks and from the events it sends.</summary>
public sealed class MomoUpdates(CommandRunner commands, NpgsqlDataSource source)
{
    public async Task<string?> ProviderAsync(Guid org, string reference, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.FirstAsync(
            $"SELECT provider FROM payment WHERE org_id={org} AND reference={reference}",
            r => r.GetString(0),
            ct
        );
    }

    /// <summary>Where Paystack pays this shop's takings. Null for a shop without its own payout account, or another provider.</summary>
    public async Task<string?> SubaccountAsync(Guid org, string reference, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.FirstAsync(
            $"""
            SELECT k.subaccount_code FROM payment p JOIN kyb_case k ON k.org_id = p.org_id
            WHERE p.org_id = {org} AND p.reference = {reference} AND p.provider = 'paystack'
            """,
            r => r.Text(0),
            ct
        );
    }

    public async Task<MomoView> ReadAsync(Guid orgId, string reference, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await MomoPayments.FindAsync(db, orgId, reference, ct)
            ?? throw new RuleException("NOT_FOUND", "Payment not found");
    }

    public Task<bool> ClaimAsync(CommandContext context, MomoCharge charge, CancellationToken ct) =>
        commands.ClaimStepAsync(
            "payment.momo.sent",
            context,
            new Checkpoint(charge.Reference, "momo-payment", "ask", "waiting"),
            new JsonObject { ["reference"] = charge.Reference, ["amount"] = charge.Amount },
            ct
        );

    /// <summary>One workflow step's answer, saved with the step. A step that ran before a crash gives its old answer.</summary>
    /// <returns>Where the payment stands after it.</returns>
    public async Task<string> RecordAsync(CommandContext context, Checkpoint at, MomoOutcome outcome, CancellationToken ct)
    {
        var saved = await commands.RunStepAsync(
            "payment.momo.updated",
            context,
            at,
            async scope =>
            {
                var status = await ChangeAsync(scope, at.InstanceId, outcome, ct);
                var output = new JsonObject { ["reference"] = at.InstanceId, ["status"] = status };
                return new Outcome<JsonObject>(output, new AuditDetails(output.DeepClone().AsObject()));
            },
            ct
        );
        return saved["status"]!.GetValue<string>();
    }

    /// <summary>
    /// Applies a charge event the provider sent, once however often it is sent. The event names no shop, so the payment it
    /// is about says whose it is.
    /// </summary>
    /// <returns>False when it is about nothing here.</returns>
    public async Task<bool> ApplyAsync(ProviderEvent sent, string appVersion, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var payment = await db.FirstAsync(
            $"SELECT org_id, amount FROM payment WHERE reference = {sent.Reference} AND provider={sent.Provider}",
            r => (OrgId: r.GetGuid(0), Amount: r.GetInt64(1)),
            ct
        );
        await db.CloseAsync();
        if (payment.OrgId == Guid.Empty || sent.Kind is not ("charge.success" or "charge.failed"))
            return false;
        if (sent.Amount != payment.Amount || (sent.Kind == "charge.success" && sent.Currency != "GHS"))
            throw new RuleException("MALFORMED", "Payment amount mismatch");
        var status = sent.Kind == "charge.success" ? MomoStatus.Confirmed : MomoStatus.Failed;
        return await commands.RunAsync(
            "payment.webhook.applied",
            new CommandContext(payment.OrgId, appVersion),
            async scope =>
            {
                if (!await FirstTimeAsync(scope, $"{sent.Kind}:{sent.Reference}", sent, ct))
                    return new Outcome<bool>(true, null);
                await ChangeAsync(scope, sent.Reference, new MomoOutcome(status, sent.TransactionId, sent.Message), ct);
                scope.Stage(new MomoMoved(scope.OrgId, sent.Reference, new MomoMessage(MomoMessage.Settled)));
                var audit = new JsonObject
                {
                    ["reference"] = sent.Reference,
                    ["kind"] = sent.Kind,
                    ["status"] = status,
                };
                return new Outcome<bool>(true, new AuditDetails(audit));
            },
            ct
        );
    }

    /// <summary>Remembers the event's identity in the transaction that acts on it.</summary>
    internal static async Task<bool> FirstTimeAsync(CommandScope scope, string key, ProviderEvent sent, CancellationToken ct) =>
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO payment_event (org_id, provider, key, reference, kind)
            VALUES ({scope.OrgId}, {sent.Provider}, {key}, {sent.Reference}, {sent.Kind}) ON CONFLICT DO NOTHING
            """,
            ct
        ) == 1;

    /// <summary>
    /// Money collected is never forgotten: once confirmed, nothing changes a payment, and a late confirmation overrules an
    /// earlier failure.
    /// </summary>
    private static async Task<string> ChangeAsync(CommandScope scope, string reference, MomoOutcome outcome, CancellationToken ct)
    {
        var reason = outcome.Status is MomoStatus.Failed or MomoStatus.Expired or MomoStatus.Code ? outcome.Message : null;
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE payment SET status = {outcome.Status}, failure_reason = {reason}, updated_at = now(),
              provider_reference = coalesce({outcome.ProviderReference}, provider_reference)
            WHERE org_id = {scope.OrgId} AND reference = {reference} AND status <> 'confirmed'
              AND (status NOT IN ('failed', 'expired') OR {outcome.Status == MomoStatus.Confirmed})
            """,
            ct
        );
        var now = await scope.Db.FirstAsync(
            $"""
            SELECT p.status, b.store_id FROM payment p JOIN branch b ON b.org_id = p.org_id AND b.id = p.branch_id
            WHERE p.org_id = {scope.OrgId} AND p.reference = {reference}
            """,
            r => (Status: r.GetString(0), StoreId: r.GetGuid(1)),
            ct
        );
        if (now.Status is null)
            throw new RuleException("NOT_FOUND", "Payment not found");
        scope.Announce(now.StoreId, Topics.Payments, 0);
        return now.Status;
    }
}
