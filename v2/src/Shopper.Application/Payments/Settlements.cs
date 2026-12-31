using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Ledger;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Payments;

public sealed class Settlements(CommandRunner commands, NpgsqlDataSource source, IMomoProvider provider)
{
    public Task RequestAsync(CommandContext context, DateOnly day, CancellationToken ct) =>
        commands.RunAsync(
            "payment.settlement.requested",
            context,
            scope =>
            {
                var id = Guid.CreateVersion7();
                scope.Stage(new SettlementRequested(scope.OrgId, day, id));
                var audit = new AuditDetails(
                    new JsonObject { ["day"] = day.ToString("yyyy-MM-dd"), ["requestId"] = id.ToString() }
                );
                return Task.FromResult(new Outcome<Guid>(id, audit));
            },
            ct
        );

    public async Task<string> AttemptAsync(
        CommandContext context,
        string instance,
        DateOnly day,
        int attempt,
        CancellationToken ct
    )
    {
        var step = $"attempt-{attempt}";
        // The box can stop after our commit but before the worker saves the result of its step.
        await using (var db = await source.OpenConnectionAsync(ct))
        {
            var previous = await db.FirstAsync(
                $"""
                SELECT output->>'status' FROM workflow_step
                WHERE org_id = {context.OrgId} AND instance_id = {instance} AND name = {step}
                """,
                r => r.GetString(0),
                ct
            );
            if (previous is not null)
                return previous;
        }

        var (payouts, reason) = await FetchAsync(day, ct);
        var status =
            payouts is not null ? "completed"
            : attempt == 5 ? "failed"
            : "waiting";
        var command = status switch
        {
            "completed" => "payment.settlement.recorded",
            "waiting" => "payment.settlement.retry",
            _ => "payment.settlement.failed",
        };
        var result = await commands.RunStepAsync(
            command,
            context,
            new Checkpoint(instance, "settlement", step, status),
            async scope =>
            {
                var output = new JsonObject
                {
                    ["day"] = day.ToString("yyyy-MM-dd"),
                    ["attempt"] = attempt,
                    ["status"] = status,
                };
                if (payouts is not null)
                    await RecordAsync(scope, payouts, output, ct);
                if (reason is not null)
                    output["reason"] = reason;
                return new Outcome<JsonObject>(output, new AuditDetails(output));
            },
            ct
        );
        return result["status"]!.GetValue<string>();
    }

    private async Task<(List<Payout>?, string?)> FetchAsync(DateOnly day, CancellationToken ct)
    {
        try
        {
            return (await provider.SettlementsAsync(day, ct), null);
        }
        catch (Exception error)
            when (error is HttpRequestException or JsonException
                || (error is OperationCanceledException && !ct.IsCancellationRequested)
            )
        {
            return (
                null,
                error switch
                {
                    JsonException => "invalid_response",
                    OperationCanceledException => "timeout",
                    HttpRequestException { StatusCode: { } code } => $"http_{(int)code}",
                    _ => "unreachable",
                }
            );
        }
    }

    // Paystack settles multiple shops together. Only matching local charges can reach the ledger, audit or workflow history.
    private static async Task RecordAsync(CommandScope scope, List<Payout> payouts, JsonObject output, CancellationToken ct)
    {
        var references = payouts.SelectMany(p => p.Lines).Select(l => l.Reference).Distinct().ToArray();
        var payments = await scope.Db.QueryAsync(
            $"""
            SELECT reference, id, amount, branch_id FROM payment
            WHERE org_id = {scope.OrgId} AND provider = 'paystack' AND reference = ANY({references})
            """,
            r => new
            {
                Reference = r.GetString(0),
                Id = r.GetGuid(1),
                Amount = r.GetInt64(2),
                Branch = r.GetGuid(3),
            },
            ct
        );
        var known = payments.ToDictionary(p => p.Reference);
        var lines = 0;
        var mismatches = 0;
        foreach (var payout in payouts)
        {
            var local = payout.Lines.Where(l => known.ContainsKey(l.Reference)).ToList();
            if (local.Count == 0)
                continue;
            var header = await scope.Db.FirstAsync(
                $"""
                INSERT INTO settlement (org_id, provider, provider_id, settled_on, amount, fees)
                VALUES ({scope.OrgId}, 'paystack', {payout.Id}, {payout.SettledOn}, 0, 0)
                ON CONFLICT (org_id, provider, provider_id) DO UPDATE SET updated_at = now()
                RETURNING id, settled_on, amount, fees
                """,
                r => (Id: r.GetGuid(0), Day: r.GetFieldValue<DateOnly>(1), Amount: r.GetInt64(2), Fees: r.GetInt64(3)),
                ct
            );
            var amount = header.Amount;
            var fees = header.Fees;
            foreach (var line in local)
            {
                var payment = known[line.Reference];
                var flag = line.Amount == payment.Amount ? "ok" : "amount_mismatch";
                var saved = await scope.Db.FirstAsync(
                    $"""
                    INSERT INTO settlement_line (org_id, settlement_id, payment_id, amount, fee, flag)
                    VALUES ({scope.OrgId}, {header.Id}, {payment.Id}, {line.Amount}, {line.Fee}, {flag})
                    ON CONFLICT (org_id, settlement_id, payment_id) DO NOTHING RETURNING id
                    """,
                    r => (Guid?)r.GetGuid(0),
                    ct
                );
                if (saved is null)
                    continue;
                var at = new DateTimeOffset(header.Day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
                await Journal.PostAsync(
                    scope,
                    new JournalEntry("settlement", saved.Value, at, payment.Branch, "MoMo settlement"),
                    [
                        new("bank", Money.Subtract(line.Amount, line.Fee)),
                        new("fees", line.Fee),
                        new("momo_clearing", -line.Amount),
                    ],
                    ct
                );
                amount = Money.Add(amount, line.Amount);
                fees = Money.Add(fees, line.Fee);
                lines++;
                if (flag != "ok")
                    mismatches++;
            }
            await scope.Db.ExecuteAsync(
                $"UPDATE settlement SET amount = {amount}, fees = {fees} WHERE org_id = {scope.OrgId} AND id = {header.Id}",
                ct
            );
        }
        output["lines"] = lines;
        output["mismatches"] = mismatches;
    }
}
