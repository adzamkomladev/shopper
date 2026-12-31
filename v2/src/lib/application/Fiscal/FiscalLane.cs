using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Archives;
using Shopper.Application.Changes;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Fiscal;

/// <param name="State">What became of the store's first waiting document.</param>
/// <param name="Attempts">How often that document was sent, when it still waits.</param>
public sealed record FiscalTurn(string State, int Attempts = 0)
{
    public const string Idle = "idle";
    public const string Settled = "settled";
    public const string Waiting = "waiting";
    public const string Busy = "busy";
}

/// <summary>
/// Sends each store's fiscal documents in the order they were recorded, one at a time. A document stays 'submitted' until
/// the SDC accepts or rejects it, and nothing behind it moves: a lost answer is asked for again by the same number.
/// </summary>
public sealed class FiscalLane(CommandRunner commands, NpgsqlDataSource source, Sdc sdc)
{
    private sealed record Document(Guid Id, string InvoiceNumber, string Payload, int Attempts);

    public async Task<FiscalTurn> SubmitNextAsync(CommandContext context, Guid storeId, CancellationToken ct)
    {
        if (!sdc.Ready)
            return new FiscalTurn(FiscalTurn.Idle);
        // Owned for as long as this transaction is open, the call included. PostgreSQL frees it when the process dies.
        await using var owner = await source.OpenConnectionAsync(ct);
        await using var held = await owner.BeginTransactionAsync(ct);
        var lane = $"fiscal:{context.OrgId}:{storeId}";
        if (!await owner.FirstAsync($"SELECT pg_try_advisory_xact_lock(hashtextextended({lane}, 0))", r => r.GetBoolean(0), ct))
            return new FiscalTurn(FiscalTurn.Busy);
        if (await ClaimAsync(context, storeId, ct) is not { } document)
            return new FiscalTurn(FiscalTurn.Idle);
        var answer = await sdc.SubmitAsync(document.InvoiceNumber, JsonNode.Parse(document.Payload)!, ct);
        await SettleAsync(context, storeId, document, answer, ct);
        return answer.Status == SdcAnswer.Unknown
            ? new FiscalTurn(FiscalTurn.Waiting, document.Attempts)
            : new FiscalTurn(FiscalTurn.Settled);
    }

    /// <summary>At start-up: wakes every store with documents waiting, such as those from before the SDC was set up.</summary>
    public async Task ResumeAsync(string appVersion, CancellationToken ct)
    {
        if (!sdc.Ready)
            return;
        await using var db = await source.OpenConnectionAsync(ct);
        var waiting = await db.QueryAsync(
            $"SELECT DISTINCT org_id, store_id FROM fiscal_doc WHERE status IN ('pending', 'submitted')",
            r => new FiscalQueued(r.GetGuid(0), r.GetGuid(1)),
            ct
        );
        foreach (var store in waiting)
        {
            try
            {
                await commands.RunAsync(
                    "fiscal.resume",
                    new CommandContext(store.OrgId, appVersion),
                    scope =>
                    {
                        scope.Stage(store);
                        return Task.FromResult(new Outcome<bool>(true, null));
                    },
                    ct
                );
            }
            catch (RuleException locked) when (locked.Code == "MOVING")
            {
                // Leave the pending documents to the new authority without holding up other shops at boot.
            }
        }
    }

    /// <summary>Queues a document v1 gave up on. This lane never gives up by itself.</summary>
    public Task<bool> RetryAsync(CommandContext context, Guid id, CancellationToken ct) =>
        commands.RunAsync(
            "fiscal.retry",
            context,
            async scope =>
            {
                var store = await scope.Db.FirstAsync(
                    $"""
                    UPDATE fiscal_doc SET status = 'pending', attempts = 0, updated_at = now()
                    WHERE org_id = {scope.OrgId} AND id = {id} AND status = 'dead' RETURNING store_id
                    """,
                    r => (Guid?)r.GetGuid(0),
                    ct
                ) ?? throw new RuleException("CONFLICT", "Only a document that was given up on can be sent again.");
                scope.Stage(new FiscalQueued(scope.OrgId, store));
                return new Outcome<bool>(true, Audit(id, new JsonObject { ["status"] = "pending" }));
            },
            ct
        );

    /// <summary>Counts the attempt before the call. One whose answer never came goes before anything still pending.</summary>
    private Task<Document?> ClaimAsync(CommandContext context, Guid storeId, CancellationToken ct) =>
        commands.RunAsync(
            "fiscal.submit",
            context,
            async scope =>
            {
                var document = await scope.Db.FirstAsync(
                    $"""
                    UPDATE fiscal_doc SET status = 'submitted', attempts = attempts + 1, updated_at = now()
                    WHERE org_id = {scope.OrgId} AND id = (
                      SELECT id FROM fiscal_doc
                      WHERE org_id = {scope.OrgId} AND store_id = {storeId} AND status IN ('pending', 'submitted')
                      ORDER BY status = 'submitted' DESC, seq LIMIT 1)
                    RETURNING id, invoice_number, payload::text, attempts
                    """,
                    r => new Document(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt32(3)),
                    ct
                );
                return new Outcome<Document?>(
                    document,
                    document is null ? null : Audit(document.Id, new JsonObject { ["attempts"] = document.Attempts })
                );
            },
            ct
        );

    private Task<bool> SettleAsync(CommandContext context, Guid storeId, Document sent, SdcAnswer answer, CancellationToken ct) =>
        commands.RunAsync(
            "fiscal.settle",
            context,
            async scope =>
            {
                var signed = answer.Signature;
                var status = answer.Status == SdcAnswer.Unknown ? "submitted" : answer.Status;
                var rejected = status == SdcAnswer.Rejected;
                var source = await scope.Db.FirstAsync(
                    $"""
                    UPDATE fiscal_doc SET status = {status}, updated_at = now(),
                      last_error = {(status == "submitted" ? answer.Message : null)},
                      sdc_id = {signed?.SdcId}, sdc_counter = {signed?.Counter}, signature = {signed?.Signature},
                      qr = {signed?.Qr}, signed_at = {signed?.SignedAt},
                      accepted_at = CASE WHEN {signed is not null} THEN now() END,
                      rejection_code = {answer.Code}, rejection_message = {(rejected ? answer.Message : null)}
                    WHERE org_id = {scope.OrgId} AND id = {sent.Id} AND status = 'submitted'
                    RETURNING sale_id, refund_id, date_trunc('hour', accepted_at, 'UTC'), order_id
                    """,
                    r =>
                        ((Guid? Sale, Guid? Refund, DateTimeOffset? Hour, Guid? Order)?)
                            (r.Maybe<Guid>(0), r.Maybe<Guid>(1), r.Maybe<DateTimeOffset>(2), r.Maybe<Guid>(3)),
                    ct
                );
                // Another process took over after this one lost the lane, and settled it already.
                if (source is not { } from)
                    return new Outcome<bool>(false, null);
                if (signed is not null)
                {
                    var mark = Signed(sent.Id, (from.Sale, from.Refund), signed);
                    await FiscalCopy.IssueAsync(scope, from.Sale, from.Order, from.Refund, mark.Payload, ct);
                    // Online invoices and their credit notes have no issuing register.
                    if (from.Sale is not null || from.Refund is not null)
                        await ChangeFeed.RecordAsync(scope, [mark], [storeId], ct);
                }
                if (from.Hour is { } hour)
                    await FiscalArchives.StartAsync(scope, storeId, hour, ct);
                var audit = new JsonObject { ["status"] = status, ["attempts"] = sent.Attempts };
                if (signed is not null)
                    (audit["sdcId"], audit["counter"]) = (signed.SdcId, signed.Counter);
                else
                    audit[rejected ? "code" : "error"] = rejected ? answer.Code : answer.Message;
                return new Outcome<bool>(true, Audit(sent.Id, audit));
            },
            ct
        );

    /// <summary>What v1's feed tells the store's tills, so a reprint can carry the signature.</summary>
    internal static FeedRow Signed(Guid id, (Guid? Sale, Guid? Refund) from, SdcSignature signed) =>
        new(
            "fiscal-doc",
            id,
            "upsert",
            new JsonObject
            {
                ["id"] = id.ToString(),
                ["saleId"] = from.Sale?.ToString(),
                ["refundId"] = from.Refund?.ToString(),
                ["sdcId"] = signed.SdcId,
                ["counter"] = signed.Counter,
                ["signature"] = signed.Signature,
                ["qr"] = signed.Qr,
                ["signedAt"] = IsoTime.Format(signed.SignedAt),
            }
        );

    private static AuditDetails Audit(Guid id, JsonObject payload) => new(payload) { Entity = "fiscal_doc", EntityId = id };
}
