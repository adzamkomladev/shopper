using Npgsql;
using Shopper.Persistence;

namespace Shopper.Application.Platform;

public sealed record RegisterSite(
    string Store,
    string Hours,
    string? Branch,
    string? Code,
    string? Device,
    string? Register,
    bool Revoked,
    DateTimeOffset? Seen
);

public sealed record SampleProduct(string Sku, string Name, bool Visible, bool Archived, DateTimeOffset Updated);

public sealed record InvitationRow(string Email, string? Role, string Status, string Channel, DateTimeOffset Until);

public sealed record RunRow(string Instance, string Type, string Step, string Status, DateTimeOffset Updated);

public sealed record ActivityRow(string Action, string? Entity, string? Actor, string? Role, string? Reason, DateTimeOffset At);

public sealed record SubscriptionRow(string Status, int Day, DateOnly Next);

public sealed record InvoiceRow(
    string Reference,
    DateOnly Start,
    DateOnly End,
    int Stores,
    int Registers,
    long Amount,
    long Vat,
    string Status,
    int Reminders,
    DateTimeOffset? Paid
);

/// <summary>Shop diagnostics for the support desk. Audit payloads, invitation tokens and payment URLs stay private.</summary>
public sealed record Support(
    DateTimeOffset Created,
    DateTimeOffset? Trading,
    int Active,
    int Archived,
    List<RegisterSite> Locations,
    List<SampleProduct> Products,
    List<InvitationRow> Invitations,
    List<RunRow> Workflows,
    SubscriptionRow? Subscription,
    List<InvoiceRow> Invoices,
    List<ActivityRow> Activity
)
{
    internal static async Task<Support> ReadAsync(NpgsqlConnection db, Guid org, CancellationToken ct)
    {
        var overview = await db.FirstAsync(
            $"""
            SELECT o.created_at,s.first_sale_at,
              (SELECT count(*)::int FROM product WHERE org_id={org} AND archived_at IS NULL),
              (SELECT count(*)::int FROM product WHERE org_id={org} AND archived_at IS NOT NULL)
            FROM org o LEFT JOIN onboarding s ON s.org_id=o.id WHERE o.id={org}
            """,
            r =>
                (
                    Created: r.GetFieldValue<DateTimeOffset>(0),
                    Trading: r.Maybe<DateTimeOffset>(1),
                    Active: r.GetInt32(2),
                    Archived: r.GetInt32(3)
                ),
            ct
        );
        return new Support(
            overview.Created,
            overview.Trading,
            overview.Active,
            overview.Archived,
            await db.QueryAsync(
                $"""
                SELECT s.name,to_char(s.opens_at,'HH24:MI')||'–'||to_char(s.closes_at,'HH24:MI'),b.name,b.code,
                    d.name,d.code,c.revoked_at IS NOT NULL,greatest(
                    (SELECT max(issued_at) FROM cashier_session WHERE org_id={org} AND device_id=d.id),
                    (SELECT max(created_at) FROM device_audit WHERE org_id={org} AND stream_id=d.id))
                FROM store s LEFT JOIN branch b ON b.org_id=s.org_id AND b.store_id=s.id
                LEFT JOIN device d ON d.org_id=b.org_id AND d.branch_id=b.id
                LEFT JOIN device_credential c ON c.org_id=d.org_id AND c.device_id=d.id
                WHERE s.org_id={org} ORDER BY s.created_at,s.id,b.created_at,b.id,d.created_at,d.id LIMIT 500
                """,
                r => new RegisterSite(
                    r.GetString(0),
                    r.GetString(1),
                    r.Text(2),
                    r.Text(3),
                    r.Text(4),
                    r.Text(5),
                    r.GetBoolean(6),
                    r.Maybe<DateTimeOffset>(7)
                ),
                ct
            ),
            await db.QueryAsync(
                $"""
                SELECT sku,name,online_visible,archived_at IS NOT NULL,updated_at FROM product
                WHERE org_id={org} ORDER BY updated_at DESC,id LIMIT 25
                """,
                r => new SampleProduct(
                    r.GetString(0),
                    r.GetString(1),
                    r.GetBoolean(2),
                    r.GetBoolean(3),
                    r.GetFieldValue<DateTimeOffset>(4)
                ),
                ct
            ),
            await db.QueryAsync(
                $"""
                SELECT i.email,r.name,i.status,i.channel,i.expires_at FROM invitation i
                LEFT JOIN role r ON r.org_id=i.org_id AND r.id=i.role_id
                WHERE i.org_id={org} ORDER BY i.created_at DESC,i.id LIMIT 100
                """,
                r => new InvitationRow(
                    r.GetString(0),
                    r.Text(1),
                    r.GetString(2),
                    r.GetString(3),
                    r.GetFieldValue<DateTimeOffset>(4)
                ),
                ct
            ),
            await db.QueryAsync(
                $"""
                SELECT instance_id,type,current_step,status,updated_at FROM workflow_run
                WHERE org_id={org} ORDER BY updated_at DESC,id LIMIT 50
                """,
                r => new RunRow(
                    r.GetString(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.GetString(3),
                    r.GetFieldValue<DateTimeOffset>(4)
                ),
                ct
            ),
            await db.FirstAsync(
                $"SELECT status,billing_day,next_invoice_on FROM subscription WHERE org_id={org}",
                r => new SubscriptionRow(r.GetString(0), r.GetInt32(1), r.GetFieldValue<DateOnly>(2)),
                ct
            ),
            await db.QueryAsync(
                $"""
                SELECT reference,period_start,period_end,stores,terminals,amount,vat,status,reminders,paid_at
                FROM invoice WHERE org_id={org} ORDER BY period_start DESC,id LIMIT 24
                """,
                r => new InvoiceRow(
                    r.GetString(0),
                    r.GetFieldValue<DateOnly>(1),
                    r.GetFieldValue<DateOnly>(2),
                    r.GetInt32(3),
                    r.GetInt32(4),
                    r.GetInt64(5),
                    r.GetInt64(6),
                    r.GetString(7),
                    r.GetInt32(8),
                    r.Maybe<DateTimeOffset>(9)
                ),
                ct
            ),
            await db.QueryAsync(
                $"""
                SELECT a.command,a.entity,u.name,a.role,a.reason,a.created_at FROM audit_log a
                LEFT JOIN "user" u ON u.org_id=a.org_id AND u.id=a.actor_id
                WHERE a.org_id={org} ORDER BY a.created_at DESC,a.id DESC LIMIT 50
                """,
                r => new ActivityRow(
                    r.GetString(0),
                    r.Text(1),
                    r.Text(2),
                    r.Text(3),
                    r.Text(4),
                    r.GetFieldValue<DateTimeOffset>(5)
                ),
                ct
            )
        );
    }
}
