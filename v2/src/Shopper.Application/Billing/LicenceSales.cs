using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Ledger;
using Shopper.Application.Payments;
using Shopper.Application.Verification;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Billing;

public sealed class LicenceSales(
    CommandRunner commands,
    NpgsqlDataSource source,
    Paystack provider,
    PublicSite site,
    LicenceIssuer issuer
)
{
    public const string Permission = "billing.manage";

    public bool Available => site.Origin is not null && provider.Ready && issuer.Available;

    public async Task<Purchase?> ReadAsync(Guid org, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.FirstAsync(
            $"""
            SELECT id,amount,vat,terminals,maintenance_months,paid_at IS NOT NULL,
                CASE WHEN status='open' THEN checkout_url END, licence IS NOT NULL
            FROM licence_purchase WHERE org_id={org} AND kind='licence'
            """,
            r => new Purchase(
                r.GetGuid(0),
                r.GetInt64(1),
                r.GetInt64(2),
                r.GetInt32(3),
                r.GetInt32(4),
                r.GetBoolean(5),
                r.Text(6),
                r.GetBoolean(7)
            ),
            ct
        );
    }

    /// <summary>The supplier tariff follows v1. Only the server quotes the purchase, and a link initializes no charge.</summary>
    public Task OpenAsync(CommandContext context, BoxOptions options, CancellationToken ct)
    {
        if (!Available)
            throw new RuleException("UNAVAILABLE", "The licence checkout is not configured.");
        if (options.ExtraTerminals is < 0 or > 9999 || options.Years is not (1 or 3))
            throw new RuleException("INVALID_OPTIONS", "Choose one or three years and up to 9,999 additional registers.");
        var net = Money.Sum([
            20_000 * Money.Cedi,
            (options.Years == 1 ? 6000L : 15000L) * Money.Cedi,
            checked(options.ExtraTerminals * 3500L * Money.Cedi),
        ]);
        var vat = Money.MulRate(net, 2000);
        var amount = Money.Sum([net, vat]);
        return commands.RunAsync(
            "billing.licence.open",
            context,
            async scope =>
            {
                await AuthorizeAsync(scope, ct);
                if (
                    await scope.Db.FirstAsync(
                        $"SELECT true FROM licence_purchase WHERE org_id={scope.OrgId} AND kind='licence'",
                        r => r.GetBoolean(0),
                        ct
                    )
                )
                    return new Outcome<bool>(false, null);
                var email = await scope.Db.FirstAsync(
                    $"""
                    SELECT u.email FROM "user" u JOIN org o ON o.id=u.org_id
                    WHERE o.id={scope.OrgId} AND o.mode='relay' AND u.id={context.ActorId}
                    """,
                    r => r.GetString(0),
                    ct
                ) ?? throw new RuleException("NOT_BOX", "Choose Box at signup to buy a licence.");
                var id = Guid.CreateVersion7();
                var url = await provider.StartCheckoutAsync(id, email, amount, new Uri(site.Origin!, "/billing/licence"), ct);
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO licence_purchase (org_id,id,reference,amount,vat,terminals,maintenance_months,checkout_url)
                    VALUES ({scope.OrgId},{id},{id.ToString()},{amount},{vat},{5 + options.ExtraTerminals},{12
                        * options.Years},{url})
                    """,
                    ct
                );
                return new Outcome<bool>(
                    true,
                    new AuditDetails(
                        new JsonObject
                        {
                            ["purchaseId"] = id.ToString(),
                            ["amount"] = amount,
                            ["vat"] = vat,
                        }
                    )
                );
            },
            ct
        );
    }

    public async Task VerifyAsync(CommandContext context, Guid reference, CancellationToken ct)
    {
        if (!provider.Ready || await ReadAsync(context.OrgId, ct) is not { Paid: false } sale || sale.Id != reference)
            return;
        var result = await provider.VerifyAsync(reference.ToString(), sale.Amount, ct);
        if (result.Status == MomoStatus.Confirmed)
            await PayAsync(context, sale.Id, sale.Amount, ct);
    }

    public async Task<bool> ApplyAsync(ProviderEvent sent, string version, CancellationToken ct)
    {
        if (
            sent is not { Kind: "charge.success", Currency: "GHS", Amount: long amount }
            || !Guid.TryParseExact(sent.Reference, "D", out var id)
        )
            return false;
        await using var db = await source.OpenConnectionAsync(ct);
        var org = await db.FirstAsync(
            $"""
            SELECT org_id FROM licence_purchase WHERE reference={sent.Reference} AND id={id} AND kind='licence'
            """,
            r => r.GetGuid(0),
            ct
        );
        await db.CloseAsync();
        return org != Guid.Empty && await PayAsync(new CommandContext(org, version), id, amount, ct);
    }

    private Task<bool> PayAsync(CommandContext context, Guid id, long amount, CancellationToken ct) =>
        commands.RunAsync(
            "billing.licence.paid",
            context,
            async scope =>
            {
                var now = DateTimeOffset.UtcNow;
                var vat = await scope.Db.FirstAsync(
                    $"""
                    UPDATE licence_purchase SET status='paid',paid_at={now},updated_at={now}
                    WHERE org_id={scope.OrgId} AND id={id} AND reference={id.ToString()} AND kind='licence'
                      AND status='open' AND amount={amount} RETURNING vat
                    """,
                    r => (long?)r.GetInt64(0),
                    ct
                );
                if (vat is null)
                    return new Outcome<bool>(false, null);
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO payment_event (org_id,provider,key,reference,kind)
                    VALUES ({scope.OrgId},'paystack',{$"charge.success:{id}"},{id.ToString()},'charge.success')
                    """,
                    ct
                );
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
                    new JournalEntry("licence", id, now, null, "Box licence"),
                    [
                        new("receivables", amount),
                        new("licence_revenue", Money.Subtract(vat.Value, amount)),
                        new("vat", -vat.Value),
                    ],
                    ct
                );
                return new Outcome<bool>(
                    true,
                    new AuditDetails(new JsonObject { ["purchaseId"] = id.ToString(), ["amount"] = amount })
                );
            },
            ct
        );

    internal static async Task AuthorizeAsync(CommandScope scope, CancellationToken ct)
    {
        if (
            scope.Context.ActorId is not { } actor
            || !await Grants.HoldsAsync(scope.Db, scope.OrgId, actor, Permission, null, DateTimeOffset.UtcNow, ct)
        )
            throw new RuleException("FORBIDDEN", "You need billing access to manage this licence.");
    }
}
