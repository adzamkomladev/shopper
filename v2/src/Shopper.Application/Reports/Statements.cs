using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Shopper.Application.Verification;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Reports;

public sealed record StatementPeriod(DateOnly From, DateOnly To);

public sealed record StatementEntry(string Kind, string? Method, long Amount, long Balance, DateTimeOffset OccurredAt);

public sealed record StatementShop(string Name);

public sealed record StatementCustomer(string Name, string Phone);

public sealed record StatementDocument(
    int V,
    StatementShop Shop,
    StatementCustomer Customer,
    StatementPeriod Period,
    long Opening,
    List<StatementEntry> Entries,
    long Closing
);

internal sealed record StatementKey(Guid LinkId, Guid OrgId, Guid CustomerId, DateOnly From, DateOnly To, long Exp);

/// <summary>V1 public links are credentials. The signature and the live, revocable row are both required.</summary>
public sealed class Statements(CommandRunner commands, string? secret)
{
    public Task<string> IssueAsync(CommandContext context, Guid customer, StatementPeriod period, CancellationToken ct)
    {
        if (secret is not { Length: >= 32 })
            throw new RuleException("UNAVAILABLE", "Configure the statement link key before sharing statements.");
        if (period.From > period.To || period.To == DateOnly.MaxValue)
            throw new RuleException("MALFORMED", "Choose a valid statement period.");
        return commands.RunAsync<string>(
            "statement.link",
            context,
            async scope =>
            {
                var expiry = DateTimeOffset.UtcNow.AddDays(30);
                var id = await scope.Db.FirstAsync(
                    $"""
                    INSERT INTO statement_link(org_id,customer_id,period_from,period_to,expires_at,created_by)
                    SELECT org_id,id,{period.From},{period.To},{expiry},{context.ActorId} FROM customer
                    WHERE org_id={scope.OrgId} AND id={customer} AND archived_at IS NULL RETURNING id
                    """,
                    r => r.GetGuid(0),
                    ct
                );
                if (id == Guid.Empty)
                    throw new RuleException("NOT_FOUND", "Choose a current customer.");
                var key = new StatementKey(id, scope.OrgId, customer, period.From, period.To, expiry.ToUnixTimeMilliseconds());
                return new(SignedLink.Create(secret, key, StatementJson.Default.StatementKey), About(id));
            },
            ct
        );
    }

    public Task RevokeAsync(CommandContext context, Guid customer, Guid id, CancellationToken ct) =>
        commands.RunAsync<bool>(
            "statement.link.revoke",
            context,
            async scope =>
            {
                var updated = await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE statement_link SET revoked_at=now(),updated_at=now()
                    WHERE org_id={scope.OrgId} AND customer_id={customer} AND id={id} AND revoked_at IS NULL
                    """,
                    ct
                );
                return new(updated > 0, updated > 0 ? About(id) : null);
            },
            ct
        );

    public async Task<StatementDocument?> OpenAsync(string token, string version, CancellationToken ct)
    {
        if (
            SignedLink.Read(secret, token, StatementJson.Default.StatementKey) is not { } link
            || link.Exp <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        )
            return null;
        return await commands.RunAsync<StatementDocument?>(
            "statement.view",
            new CommandContext(link.OrgId, version),
            async scope =>
            {
                var account = await scope.Db.FirstAsync(
                    $"""
                    UPDATE statement_link l SET view_count=view_count+1,viewed_at=now()
                    FROM org o,customer c
                    WHERE l.org_id={link.OrgId} AND l.customer_id={link.CustomerId} AND l.id={link.LinkId}
                      AND l.period_from={link.From} AND l.period_to={link.To}
                      AND l.revoked_at IS NULL AND l.expires_at>now() AND o.id=l.org_id
                      AND c.id=l.customer_id AND c.org_id=l.org_id RETURNING o.name,c.name,c.phone
                    """,
                    r => new
                    {
                        Shop = r.GetString(0),
                        Name = r.GetString(1),
                        Phone = r.GetString(2),
                    },
                    ct
                );
                if (account is null)
                    return new(null, null);
                var start = link.From.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                var end = link.To.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(1);
                var opening = await scope.Db.FirstAsync(
                    $"""
                    SELECT coalesce(sum(amount),0)::bigint FROM credit_entry
                    WHERE org_id={link.OrgId} AND customer_id={link.CustomerId} AND occurred_at<{start}
                    """,
                    r => r.GetInt64(0),
                    ct
                );
                var entries = await scope.Db.QueryAsync(
                    $"""
                    SELECT kind,method,amount,({opening}::bigint+sum(amount) OVER (ORDER BY occurred_at,id))::bigint,occurred_at
                    FROM credit_entry WHERE org_id={link.OrgId} AND customer_id={link.CustomerId}
                    AND occurred_at>={start} AND occurred_at<{end} ORDER BY occurred_at,id
                    """,
                    r => new StatementEntry(
                        r.GetString(0),
                        r.IsDBNull(1) ? null : r.GetString(1),
                        r.GetInt64(2),
                        r.GetInt64(3),
                        r.Time(4)
                    ),
                    ct
                );
                return new(
                    new StatementDocument(
                        1,
                        new(account.Shop),
                        new(account.Name, account.Phone),
                        new(link.From, link.To),
                        opening,
                        entries,
                        entries.LastOrDefault()?.Balance ?? opening
                    ),
                    About(link.LinkId)
                );
            },
            ct
        );
    }

    private static AuditDetails About(Guid id) =>
        new(new JsonObject { ["linkId"] = id.ToString() }) { Entity = "statement_link", EntityId = id };
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
)]
[JsonSerializable(typeof(StatementKey))]
internal sealed partial class StatementJson : JsonSerializerContext;
