using System.Globalization;
using System.Text.Json.Nodes;
using Shopper.Application.Workflows;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Billing;

/// <summary>One platform invoice per month. Raising the invoice never collects money or grants access.</summary>
public sealed partial class BillingFlow(CommandRunner commands, BillingCheckout? checkout = null) : CaseFlow(commands, "billing")
{
    public Task ScheduleAsync(CommandContext context, DateOnly period, CancellationToken ct) =>
        Commands.RunAsync(
            "billing.scheduled",
            context,
            async scope =>
            {
                var key = $"billing-{scope.OrgId}-{period:yyyy-MM-dd}";
                if (!await scope.ClaimAsync(key, Kind, ct))
                    return new Outcome<bool>(false, null);
                var subscription = await scope.Db.FirstAsync(
                    $"""
                    SELECT id FROM subscription WHERE org_id={scope.OrgId} AND next_invoice_on={period}
                    """,
                    r => (Guid?)r.GetGuid(0),
                    ct
                ) ?? throw new RuleException("NOT_FOUND", "There is no subscription due then.");
                scope.Stage(new CaseMoved(scope.OrgId, Kind, subscription, key, false));
                return new Outcome<bool>(true, About(subscription, key, "scheduled"));
            },
            ct
        );

    protected override Task<string?> KeyAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"SELECT next_invoice_on FROM subscription WHERE org_id={scope.OrgId} AND id={id}",
            r => $"billing-{scope.OrgId}-{r.GetFieldValue<DateOnly>(0):yyyy-MM-dd}",
            ct
        );

    protected override Task<(Guid Id, string? Key)> WakeTargetAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"""
            SELECT s.id, i.period_start FROM invoice i JOIN subscription s ON s.org_id=i.org_id
            WHERE i.org_id={scope.OrgId} AND i.id={id}
            """,
            r => (r.GetGuid(0), (string?)$"billing-{scope.OrgId}-{r.GetFieldValue<DateOnly>(1):yyyy-MM-dd}"),
            ct
        );

    protected override async Task<CaseWait> AdvanceAsync(CommandScope scope, Guid id, string key, CancellationToken ct)
    {
        if (!scope.Hosted)
            return new CaseWait();
        var period = DateOnly.ParseExact(key[^10..], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var due = new DateTimeOffset(period.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        if (due > DateTimeOffset.UtcNow)
            return new CaseWait(due);
        var existing = await scope.Db.FirstAsync(
            $"SELECT id,status FROM invoice WHERE org_id={scope.OrgId} AND period_start={period}",
            r => (Id: r.GetGuid(0), Status: r.GetString(1)),
            ct
        );
        if (existing.Id != Guid.Empty)
            return existing.Status == "open"
                ? await FollowAsync(scope, existing.Id, key, due, ct)
                : await EndAsync(scope, id, key, existing.Status, "billing.settled", ct);

        var result = await CommandRunner.StepAsync(
            scope,
            new Checkpoint(key, Kind, "issue", "waiting"),
            async current =>
            {
                var org = current.OrgId;
                var charge = await PriceAsync(current, ct);
                // Shopper's own supplier tariff, independent of the retailer's dated point-of-sale rules.
                var vat = Money.MulRate(charge.Net, 2000);
                var amount = Money.Add(charge.Net, vat);
                var invoice = Guid.CreateVersion7();
                var until = period.AddMonths(1);
                if (
                    await current.Db.ExecuteAsync(
                        $"""
                        UPDATE subscription SET next_invoice_on={until},updated_at=now()
                        WHERE org_id={org} AND id={id} AND next_invoice_on={period}
                        """,
                        ct
                    ) != 1
                )
                    throw new RuleException("CONFLICT", "The subscription period changed.");
                await current.Db.ExecuteAsync(
                    $"""
                    INSERT INTO invoice(id,org_id,reference,period_start,period_end,stores,terminals,vat,amount,status)
                    VALUES ({invoice},{org},{invoice.ToString()},{period},{until},{charge.Stores},{charge.Registers},{vat},{amount},
                      {(amount == 0 ? "void" : "open")})
                    """,
                    ct
                );
                var output = new JsonObject
                {
                    ["id"] = invoice.ToString(),
                    ["amount"] = amount,
                    ["vat"] = vat,
                };
                return new Outcome<JsonObject>(output, new AuditDetails(output) { Entity = "invoice", EntityId = invoice });
            },
            ct
        );
        if (result.Audit is { } audit)
            await scope.AuditAsync("billing.invoice.issued", audit, ct);
        // The hosted service owns recurring terms. A standalone invoice worker can still issue one period.
        if (checkout is not null)
            await BillingSchedule.StartAsync(scope, ct);
        return result.Output["amount"]!.GetValue<long>() == 0
            ? await EndAsync(scope, id, key, "void", "billing.settled", ct)
            : new CaseWait(DateTimeOffset.UtcNow);
    }

    private static async Task<(int Stores, int Registers, long Net)> PriceAsync(CommandScope scope, CancellationToken ct)
    {
        var sites = await scope.Db.FirstAsync(
            $"""
            SELECT (SELECT count(*)::int FROM relay_box WHERE org_id=o.id AND online_orders AND revoked_at IS NULL)
            FROM org o WHERE id={scope.OrgId} AND mode='relay'
            """,
            r => (int?)r.GetInt32(0),
            ct
        );
        if (sites is { } count)
            return (count, 0, Money.MulQuantity(4_000_000, count * 1000L));
        var registers = await scope.Db.QueryAsync(
            $"""
            SELECT count(c.id)::int FROM store s
            LEFT JOIN branch b ON b.org_id=s.org_id AND b.store_id=s.id
            LEFT JOIN device d ON d.org_id=b.org_id AND d.branch_id=b.id
            LEFT JOIN device_credential c ON c.org_id=d.org_id AND c.device_id=d.id AND c.revoked_at IS NULL
            WHERE s.org_id={scope.OrgId} GROUP BY s.id
            """,
            r => r.GetInt32(0),
            ct
        );
        var net = Money.Sum(
            registers.Select(n =>
                Money.Sum([
                    5_500_000,
                    Money.MulQuantity(3_000_000, Math.Clamp(n - 1, 0, 2) * 1000L),
                    Money.MulQuantity(2_500_000, Math.Max(0, n - 3) * 1000L),
                ])
            )
        );
        return (registers.Count, registers.Sum(), net);
    }
}
