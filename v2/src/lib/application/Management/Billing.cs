using Shopper.Application.Billing;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> BillingAsync(CancellationToken ct)
    {
        var subscription = await Db.FirstAsync(
            $"SELECT status,next_invoice_on::text FROM subscription WHERE org_id={Org}",
            r => $"{r.GetString(0).Replace('_', ' ')} · Next invoice {r.GetString(1)}",
            ct
        );
        var rows = await Db.QueryAsync(
            $"""
            WITH bills AS (
                SELECT id,'invoice' AS kind,period_start AS day,period_end::text AS until,stores,terminals,amount,vat,
                    status,checkout_url,reference,updated_at,reminders FROM invoice WHERE org_id={Org}
                UNION ALL
                SELECT id,kind,coalesce(renews_until,created_at::date),licence->>'maintenanceUntil',
                    0,terminals,amount,vat,status,checkout_url,reference,updated_at,0 FROM licence_purchase WHERE org_id={Org}
            )
            SELECT id,kind,day,until,stores,terminals,amount,vat,status,checkout_url,reference,updated_at::text,reminders
            FROM bills WHERE ({Target}::text IS NULL OR id::text={Target})
                AND concat_ws(' ',kind,day,reference,status) ILIKE {Pattern}
            ORDER BY status='open' DESC,day DESC,id LIMIT {Limit} OFFSET {Offset}
            """,
            r =>
            {
                var kind = r.GetString(1);
                var day = r.GetFieldValue<DateOnly>(2);
                var status = r.GetString(8);
                var label = kind switch
                {
                    "invoice" => $"Invoice · {day:yyyy-MM-dd} to {r.Text(3)}",
                    "renewal" => $"Box support renewal · {day:yyyy-MM-dd}",
                    _ => "Box licence",
                };
                var service = kind switch
                {
                    "invoice" => $"{r.GetInt32(4)} stores · {r.GetInt32(5)} registers · {r.GetInt32(12)} reminders",
                    "licence" when r.Text(3) is { } until => $"{r.GetInt32(5)} registers · Support until {until}",
                    _ => $"{r.GetInt32(5)} registers",
                };
                var pay =
                    status == "open"
                    && (
                        BillingCheckout.Verified(r.Text(9)) is not null
                        || kind == "invoice" && r.IsDBNull(9) && Checkout.Available && r.GetString(10) == r.GetGuid(0).ToString()
                    );
                var detail = $"{status} · {service} · VAT {Money.Format(r.GetInt64(7))} · {r.GetString(10)}";
                if (status == "open" && !pay)
                    detail += " · Contact support for payment";
                var actions = new List<DeskAction>();
                if (pay)
                    actions.Add(new("pay", "Pay with Paystack", []));
                if (status == "open" && Checkout.CanCheck)
                    actions.Add(new("check", "Check payment", []));
                return new DeskRow(
                    r.GetGuid(0).ToString(),
                    label,
                    detail,
                    Money.Format(r.GetInt64(6)),
                    r.GetString(11),
                    [.. actions]
                );
            },
            ct
        );
        return new Section(subscription is null ? "Box licences and support" : $"Subscription · {subscription}", [], rows);
    }

    public async Task<string?> CheckoutAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        if (!Wide(LicenceSales.Permission) || !Guid.TryParse(edit.Id, out var id))
            throw Denied();
        if (edit.Action == "check")
        {
            await Checkout.CheckAsync(scope, id, ct);
            return null;
        }
        if (edit.Action != "pay")
            throw Denied();
        var purchase = await Db.FirstAsync(
            $"SELECT checkout_url FROM licence_purchase WHERE org_id={Org} AND id={id} AND status='open'",
            r => r.GetString(0),
            ct
        );
        var url = purchase is null ? await Checkout.InvoiceAsync(scope, id, ct) : BillingCheckout.Verified(purchase);
        return url ?? throw new RuleException("UNAVAILABLE", "The payment link is unavailable. Check with support.");
    }
}
