using System.Text.Json.Nodes;
using Shopper.Application.Payments;
using Shopper.Application.Verification;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Billing;

public sealed record BillingNotice(Guid OrgId, Guid Delivery, Guid Owner, Guid Bill, string Kind) : Job(OrgId);

public sealed class BillingCheckout(Paystack provider, PublicSite site, LicenceSales sales)
{
    internal bool Available => provider.Ready && site.Origin is not null;
    internal bool CanCheck => provider.Ready;
    internal bool Renewals => sales.Available;

    public static string? Verified(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url)
        && url.Scheme == "https"
        && url.IsDefaultPort
        && url.Host == "checkout.paystack.com"
        && url.UserInfo.Length == 0
        && url.AbsolutePath.Length > 1
            ? url.AbsoluteUri
            : null;

    internal async Task CheckAsync(CommandScope scope, Guid id, CancellationToken ct)
    {
        var bill = await scope.Db.FirstAsync(
            $"""
            SELECT reference,amount,true FROM invoice WHERE org_id={scope.OrgId} AND id={id} AND status='open'
            UNION ALL
            SELECT reference,amount,false FROM licence_purchase WHERE org_id={scope.OrgId} AND id={id} AND status='open'
            """,
            r => (Reference: r.GetString(0), Amount: r.GetInt64(1), Invoice: r.GetBoolean(2)),
            ct
        );
        if (!CanCheck || bill.Reference is null)
            throw new RuleException("UNAVAILABLE", "This payment cannot be checked right now.");
        var result = await provider.VerifyAsync(bill.Reference, bill.Amount, ct);
        if (result.Status is MomoStatus.Failed or MomoStatus.Expired)
            throw new RuleException("PAYMENT_FAILED", "The provider reports this payment failed. The bill is still open.");
        if (result.Status != MomoStatus.Confirmed)
            throw new RuleException("PAYMENT_PENDING", "Payment is pending. Check again before paying.");
        var paid = new ProviderEvent("charge.success", bill.Reference, bill.Amount, Currency: "GHS");
        var outcome = await sales.SettleAsync(scope, paid, bill.Invoice, ct);
        if (outcome.Audit is { } audit)
            await scope.AuditAsync(bill.Invoice ? "billing.invoice.paid" : "billing.licence.paid", audit, ct);
    }

    internal async Task<string?> InvoiceAsync(CommandScope scope, Guid id, CancellationToken ct)
    {
        var row = await scope.Db.FirstAsync(
            $"""
            SELECT reference,amount,checkout_url FROM invoice WHERE org_id={scope.OrgId} AND id={id} AND status='open'
            """,
            r => (Reference: r.GetString(0), Amount: r.GetInt64(1), Url: r.Text(2)),
            ct
        );
        if (row.Url is not null)
            return Verified(row.Url);
        if (!Available || row.Reference != id.ToString() || await OwnerAsync(scope, ct) is not { } email)
            return null;
        var link = await provider.StartCheckoutAsync(id, email, row.Amount, new Uri(site.Origin!, "/manage?section=billing"), ct);
        if (Verified(link) is not { } url)
            throw new RuleException("CHECKOUT_FAILED", "Check the billing payment link with support.");
        await scope.Db.ExecuteAsync(
            $"UPDATE invoice SET checkout_url={url},updated_at=now() WHERE org_id={scope.OrgId} AND id={id}",
            ct
        );
        return url;
    }

    internal async Task<Guid?> RenewalAsync(CommandScope scope, Guid licence, DateOnly until, CancellationToken ct)
    {
        var original = await scope.Db.FirstAsync(
            $"""
            SELECT p.terminals,r.id,w.id FROM licence_purchase p
            JOIN workflow_run w ON w.org_id=p.org_id AND w.instance_id={$"renewal-{licence}-{until:yyyy-MM-dd}"} AND w.engine='runwick'
            LEFT JOIN licence_purchase r ON r.org_id=p.org_id AND r.renews_licence_id=p.licence_id AND r.renews_until={until}
            WHERE p.org_id={scope.OrgId} AND p.licence_id={licence} AND p.status='paid'
             AND p.licence->>'maintenanceUntil'={until.ToString("yyyy-MM-dd")}
             AND NOT EXISTS(SELECT FROM licence_revocation WHERE org_id=p.org_id AND licence_id=p.licence_id)
            """,
            r => (Terminals: r.GetInt32(0), Renewal: r.Maybe<Guid>(1), Reference: r.GetGuid(2)),
            ct
        );
        if (original.Renewal is { } existing)
            return existing;
        if (!Renewals || original.Terminals == 0 || await OwnerAsync(scope, ct) is not { } email)
            return null;

        // The term's persisted UUID survives a lost response from Paystack.
        var id = original.Reference;
        const long net = 6000 * Money.Cedi;
        var vat = Money.MulRate(net, 2000);
        var amount = Money.Add(net, vat);
        var link = await provider.StartCheckoutAsync(id, email, amount, new Uri(site.Origin!, "/manage?section=billing"), ct);
        if (Verified(link) is not { } url)
            throw new RuleException("CHECKOUT_FAILED", "Check the billing payment link with support.");
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO licence_purchase (org_id,id,reference,kind,amount,vat,terminals,maintenance_months,checkout_url,
                renews_licence_id,renews_until)
            VALUES ({scope.OrgId},{id},{id.ToString()},'renewal',{amount},{vat},{original.Terminals},12,{url},{licence},{until})
            """,
            ct
        );
        await scope.AuditAsync(
            "billing.renewal.open",
            new AuditDetails(
                new JsonObject
                {
                    ["purchaseId"] = id.ToString(),
                    ["licenceId"] = licence.ToString(),
                    ["amount"] = amount,
                    ["vat"] = vat,
                }
            )
            {
                EntityId = id,
            },
            ct
        );
        return id;
    }

    internal async Task NotifyAsync(CommandScope scope, Guid bill, string kind, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(site.Key) || string.IsNullOrEmpty(site.From) || site.Origin is null)
            return;
        var owners = await scope.Db.QueryAsync(
            $"""
            SELECT m.user_id FROM member m JOIN role r ON r.org_id=m.org_id AND r.id=m.role_id
            WHERE m.org_id={scope.OrgId} AND m.deactivated_at IS NULL AND r.protected_owner
            """,
            r => r.GetGuid(0),
            ct
        );
        foreach (var owner in owners)
            scope.Stage(new BillingNotice(scope.OrgId, Guid.CreateVersion7(), owner, bill, kind));
    }

    private static Task<string?> OwnerAsync(CommandScope scope, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"""
            SELECT u.email FROM member m JOIN role r ON r.org_id=m.org_id AND r.id=m.role_id
            JOIN "user" u ON u.org_id=m.org_id AND u.id=m.user_id
            WHERE m.org_id={scope.OrgId} AND m.deactivated_at IS NULL AND r.protected_owner
            ORDER BY u.id LIMIT 1
            """,
            r => r.GetString(0),
            ct
        );
}
