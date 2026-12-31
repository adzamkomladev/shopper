using System.Text.Json.Nodes;
using Shopper.Application.Ledger;
using Shopper.Application.Payments;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Billing;

public sealed partial class LicenceSales
{
    // v1's payment reference is the lookup key. Never infer the organization from callback metadata.
    public async Task<bool> ApplyAsync(ProviderEvent sent, string version, CancellationToken ct)
    {
        if (sent is not { Provider: "paystack", Kind: "charge.success", Currency: "GHS", Amount: > 0 })
            return false;
        await using var db = await source.OpenConnectionAsync(ct);
        var target = await db.FirstAsync(
            $"""
            SELECT org_id,true FROM invoice WHERE reference={sent.Reference}
            UNION ALL
            SELECT org_id,false FROM licence_purchase WHERE reference={sent.Reference}
            """,
            r => (Org: r.GetGuid(0), Invoice: r.GetBoolean(1)),
            ct
        );
        await db.CloseAsync();
        if (target.Org == Guid.Empty)
            return false;
        await SettleAsync(new CommandContext(target.Org, version), sent, target.Invoice, ct);
        return true;
    }

    private Task SettleAsync(CommandContext context, ProviderEvent sent, bool invoice, CancellationToken ct) =>
        commands.RunAsync(
            invoice ? "billing.invoice.paid" : "billing.licence.paid",
            context,
            scope => SettleAsync(scope, sent, invoice, ct),
            ct
        );

    internal async Task<Outcome<bool>> SettleAsync(CommandScope scope, ProviderEvent sent, bool invoice, CancellationToken ct)
    {
        var amount = sent.Amount!.Value;
        var reference = sent.Reference;
        var id = invoice
            ? await scope.Db.FirstAsync(
                $"""
                SELECT id FROM invoice WHERE org_id={scope.OrgId} AND reference={reference}
                  AND status='open' AND amount={amount} FOR UPDATE
                """,
                r => r.GetGuid(0),
                ct
            )
            : await scope.Db.FirstAsync(
                $"""
                SELECT id FROM licence_purchase WHERE org_id={scope.OrgId} AND reference={reference}
                  AND status='open' AND amount={amount} FOR UPDATE
                """,
                r => r.GetGuid(0),
                ct
            );
        if (id == Guid.Empty || !await MomoUpdates.FirstTimeAsync(scope, $"charge.success:{reference}", sent, ct))
            return new Outcome<bool>(false, null);

        var now = DateTimeOffset.UtcNow;
        if (invoice)
            await InvoiceAsync(scope, id, now, ct);
        else
            await PurchaseAsync(scope, id, amount, now, ct);
        var audit = new JsonObject { [invoice ? "id" : "purchaseId"] = id.ToString(), ["amount"] = amount };
        return new Outcome<bool>(
            true,
            new AuditDetails(audit) { Entity = invoice ? "invoice" : "licence_purchase", EntityId = id }
        );
    }

    // A platform invoice updates access. Its payer's bank account isn't known to the retailer's ledger.
    private static async Task InvoiceAsync(CommandScope scope, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        var period = await scope.Db.FirstAsync(
            $"""
            UPDATE invoice SET status='paid',paid_at={now},updated_at={now}
            WHERE org_id={scope.OrgId} AND id={id} RETURNING period_start
            """,
            r => r.GetFieldValue<DateOnly>(0),
            ct
        );
        var subscription = await scope.Db.FirstAsync(
            $"""
            UPDATE subscription SET updated_at={now}, status=CASE WHEN EXISTS(
              SELECT FROM invoice WHERE org_id={scope.OrgId} AND status='open' AND period_start<={Accra.Day(now).AddDays(-14)}
            ) THEN 'read_only' ELSE 'active' END
            WHERE org_id={scope.OrgId} RETURNING id
            """,
            r => r.GetGuid(0),
            ct
        );
        var key = $"billing-{scope.OrgId}-{period:yyyy-MM-dd}";
        if (subscription != Guid.Empty && await scope.OwnedAsync(key, "billing", ct) == "waiting")
            scope.Stage(new CaseMoved(scope.OrgId, "billing", subscription, key, true));
    }

    private async Task PurchaseAsync(CommandScope scope, Guid id, long amount, DateTimeOffset now, CancellationToken ct)
    {
        var sale = await scope.Db.FirstAsync(
            $"""
            UPDATE licence_purchase SET status='paid',paid_at={now},updated_at={now}
            WHERE org_id={scope.OrgId} AND id={id} RETURNING vat,renews_licence_id,renews_until,maintenance_months
            """,
            r => (Vat: r.GetInt64(0), Licence: r.Maybe<Guid>(1), Until: r.Maybe<DateOnly>(2), Months: r.GetInt32(3)),
            ct
        );
        if (sale.Licence is { } licence)
            await ExtendAsync(scope, licence, sale.Until!.Value, sale.Months, now, ct);

        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO ledger_account (org_id,code,name,type,system_key)
            VALUES ({scope.OrgId},'4090','Box licence revenue','income','licence_revenue')
            ON CONFLICT (org_id,system_key) DO NOTHING
            """,
            ct
        );
        await Journal.PostAsync(
            scope,
            new JournalEntry("licence", id, now, null, sale.Licence is null ? "Box licence" : "Box support renewal"),
            [new("receivables", amount), new("licence_revenue", Money.Subtract(sale.Vat, amount)), new("vat", -sale.Vat)],
            ct
        );
    }

    private async Task ExtendAsync(
        CommandScope scope,
        Guid licence,
        DateOnly until,
        int months,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var original = await scope.Db.FirstAsync(
            $"""
            SELECT licence->>'site',licence->>'machine',licence->>'key',terminals
            FROM licence_purchase WHERE org_id={scope.OrgId} AND licence_id={licence} AND status='paid'
              AND licence->>'maintenanceUntil'={until.ToString("yyyy-MM-dd")} AND licence->>'id'={licence.ToString()}
              AND licence->>'org'={scope.OrgId.ToString()} FOR UPDATE
            """,
            r => new
            {
                Site = r.GetString(0),
                Box = new MachineRequest(r.GetString(1), r.GetString(2)),
                Terminals = r.GetInt32(3),
            },
            ct
        ) ?? throw new RuleException("CONFLICT", "The original support term has changed. Check the renewal with support.");
        var next = until.AddMonths(months);
        var signed = issuer.Issue(
            scope.OrgId,
            licence,
            original.Site,
            original.Box,
            original.Terminals,
            next.ToString("yyyy-MM-dd"),
            now
        );
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE licence_purchase SET licence={signed},updated_at={now}
            WHERE org_id={scope.OrgId} AND licence_id={licence}
            """,
            ct
        );
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE relay_box SET maintenance_until={next},updated_at={now}
            WHERE org_id={scope.OrgId} AND licence_id={licence}
            """,
            ct
        );
        var key = $"renewal-{licence}-{until:yyyy-MM-dd}";
        if (await scope.OwnedAsync(key, "renewal", ct) == "waiting")
            scope.Stage(new CaseMoved(scope.OrgId, "renewal", licence, key, true));
        await BillingSchedule.StartAsync(scope, ct, renewals: true);
    }
}
