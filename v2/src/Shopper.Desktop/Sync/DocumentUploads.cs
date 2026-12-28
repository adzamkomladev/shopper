using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Customers;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Sync;

namespace Shopper.Desktop.Sync;

/// <summary>One document waiting for the server, with the proof of the session that made it.</summary>
/// <param name="Again">The server took it once, and was then put back from an older backup.</param>
internal sealed record WaitingDocument(Guid Id, string Payload, string Proof, int Attempts, long? NotBefore, bool Again);

/// <summary>
/// Everything but sales: customers, payments onto accounts and refunds. Each kind goes up oldest first. A refusal is
/// final and stays here with its reason; any other failure is tried again later and holds back only its own kind.
/// </summary>
internal sealed class DocumentUploads(RegisterFile register, ShopClient client, LocalStore store, LocalCommands commands)
{
    /// <summary>The columns v1 gave every one of these tables.</summary>
    private sealed record Lane(LocalName Table, string Entity, string Accept, string Reject, string Failed, LocalName Ready);

    private static readonly Lane Customers = new(
        new("customer_upload"),
        "customer_upload",
        "customer.upload.accept",
        "customer.upload.reject",
        "customer.upload.failed",
        new("1 = 1")
    );

    // The account has to exist on the server before money can go onto it.
    private static readonly Lane Payments = new(
        new("account_payment"),
        "account_payment",
        "account.payment.upload.accept",
        "account.payment.upload.reject",
        "account.payment.upload.failed",
        new(
            """
            NOT EXISTS (SELECT 1 FROM customer_upload c WHERE c.org_id = d.org_id AND c.customer_id = d.customer_id
              AND c.accepted_at IS NULL AND c.blocked_code IS NULL)
            """
        )
    );

    // A refund of a sale the server has not taken yet would be refused for good.
    private static readonly Lane Refunds = new(
        new("refund"),
        "refund",
        "refund.accept",
        "refund.reject",
        "refund.upload.failed",
        new(
            """
            NOT EXISTS (SELECT 1 FROM outbox o JOIN local_sale l ON l.org_id = o.org_id AND l.device_id = o.device_id
              AND l.local_id = o.local_id WHERE l.org_id = d.org_id AND l.id = d.original_sale_id)
            """
        )
    );

    /// <returns>Whether the server answered for any of them.</returns>
    public async Task<bool> RunAsync(CancellationToken ct) =>
        await DrainAsync(Customers, SendCustomerAsync, ct)
        | await DrainAsync(Payments, SendPaymentAsync, ct)
        | await DrainAsync(Refunds, SendRefundAsync, ct);

    public Task<(int Pending, int Blocked)> CountAsync() =>
        store.ReadAsync(db =>
        {
            var lanes = new[] { Customers, Payments, Refunds }.Select(lane =>
                db.First(
                    $"""
                    SELECT count(*) FILTER (WHERE blocked_code IS NULL), count(*) FILTER (WHERE blocked_code IS NOT NULL)
                    FROM {lane.Table} WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND accepted_at IS NULL
                    """,
                    r => (Pending: r.GetInt32(0), Blocked: r.GetInt32(1))
                )
            );
            return lanes.Aggregate((a, b) => (a.Pending + b.Pending, a.Blocked + b.Blocked));
        });

    private async Task<bool> DrainAsync(
        Lane lane,
        Func<WaitingDocument, CancellationToken, Task<(string? Result, Rejection? No)>> send,
        CancellationToken ct
    )
    {
        var settled = false;
        while (await store.ReadAsync(db => Next(db, lane)) is { } document)
        {
            if (document.NotBefore > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                break;
            try
            {
                var (result, refused) = await send(document, ct);
                // It was right once, so what it names is what is missing: another till still has to send that.
                if (document.Again && refused is { Code: "NOT_FOUND" or "INVALID_REFERENCE" })
                {
                    await PostponeAsync(lane, document, refused.Message);
                    continue;
                }
                await SettleAsync(lane, document, result, refused);
                settled = true;
            }
            catch (Exception failed) when (failed is ServerRefused or ServerUnreachable)
            {
                await PostponeAsync(lane, document, failed.Message);
                break;
            }
        }
        return settled;
    }

    /// <summary>The oldest one. A document that waits for another till's stands aside until its next try.</summary>
    private WaitingDocument? Next(SqliteConnection db, Lane lane) =>
        db.First(
            $"""
            SELECT d.id, d.payload, coalesce(s.proof, ''), d.attempts, d.next_attempt_at, d.result IS NOT NULL FROM {lane.Table} d
            LEFT JOIN host_session s ON s.id = d.session_id
            WHERE d.org_id = {register.OrgId} AND d.device_id = {register.DeviceId} AND d.accepted_at IS NULL
              AND d.blocked_code IS NULL AND {lane.Ready} AND (d.result IS NULL OR coalesce(d.next_attempt_at, 0)
                <= {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}) ORDER BY d.rowid LIMIT 1
            """,
            r => new WaitingDocument(r.Id(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.Long(4), r.GetBoolean(5))
        );

    private Task SettleAsync(Lane lane, WaitingDocument document, string? result, Rejection? refused)
    {
        var audit = new JsonObject { ["uploadId"] = document.Id.ToString() };
        if (refused is not null)
            (audit["code"], audit["reason"]) = (refused.Code, refused.Message);
        return commands.RunAsync(refused is null ? lane.Accept : lane.Reject, new LocalActor(), db =>
        {
            DateTimeOffset? accepted = refused is null ? DateTimeOffset.UtcNow : null;
            db.Execute(
                $"""
                UPDATE {lane.Table} SET accepted_at = {accepted}, result = {result}, next_attempt_at = NULL,
                  blocked_code = {refused?.Code}, blocked_reason = {refused?.Message} WHERE id = {document.Id}
                """
            );
            if (lane == Customers && result is not null)
                CustomerLookup.Project(
                    db,
                    register.OrgId,
                    JsonSerializer.Deserialize(result, ContractsJson.Default.CustomerReply)!.Accepted!.Customer
                );
            return (0, new LocalAudit(audit, lane.Entity, document.Id));
        });
    }

    private Task PostponeAsync(Lane lane, WaitingDocument document, string reason) =>
        commands.RunAsync(lane.Failed, new LocalActor(), db =>
        {
            var wait = TimeSpan.FromSeconds(Math.Min(3600, 5 << Math.Min(document.Attempts, 10)));
            var next = (DateTimeOffset.UtcNow + wait).ToUnixTimeMilliseconds();
            db.Execute($"UPDATE {lane.Table} SET attempts = attempts + 1, next_attempt_at = {next} WHERE id = {document.Id}");
            var audit = new JsonObject { ["uploadId"] = document.Id.ToString(), ["reason"] = reason };
            return (0, new LocalAudit(audit, lane.Entity, document.Id));
        });

    private async Task<(string?, Rejection?)> SendCustomerAsync(WaitingDocument document, CancellationToken ct)
    {
        var change = JsonSerializer.Deserialize(document.Payload, ContractsJson.Default.CustomerEvent)!;
        var reply = await client.SendCustomerAsync(new(document.Id, document.Proof, change), ct);
        return (
            reply.Accepted is null ? null : JsonSerializer.Serialize(reply, ContractsJson.Default.CustomerReply),
            reply.Rejected
        );
    }

    private async Task<(string?, Rejection?)> SendPaymentAsync(WaitingDocument document, CancellationToken ct)
    {
        var payment = JsonSerializer.Deserialize(document.Payload, ContractsJson.Default.AccountPaymentEvent)!;
        var reply = await client.SendAccountPaymentAsync(new(document.Id, document.Proof, payment), ct);
        return (JsonSerializer.Serialize(reply, ContractsJson.Default.AccountPaymentReply), reply.Rejected);
    }

    private async Task<(string?, Rejection?)> SendRefundAsync(WaitingDocument document, CancellationToken ct)
    {
        using var refund = JsonDocument.Parse(document.Payload);
        var reply = await client.SendRefundAsync(new(document.Id, document.Proof, refund.RootElement, document.Again), ct);
        return (JsonSerializer.Serialize(reply, ContractsJson.Default.RefundReply), reply.Rejected);
    }
}
