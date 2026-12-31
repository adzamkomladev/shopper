using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Store;

public sealed record ShopSession(Guid Id, Guid Account, string Phone)
{
    public static async Task<ShopSession?> ReadAsync(NpgsqlConnection db, Guid org, string? token, CancellationToken ct)
    {
        if (token is not { Length: 43 })
            return null;
        return await db.FirstAsync(
            $"""
            SELECT s.id,a.id,a.phone FROM shop_session s JOIN shop_account a ON a.org_id=s.org_id AND a.id=s.account_id
            WHERE s.org_id={org} AND s.token_digest={CanonicalJson.Sha256(token)} AND s.revoked_at IS NULL AND s.expires_at>now()
            """,
            r => new ShopSession(r.GetGuid(0), r.GetGuid(1), r.GetString(2)),
            ct
        );
    }

    public Task EndAsync(CommandRunner commands, CommandContext context, CancellationToken ct) =>
        commands.RunAsync(
            "shop.logout",
            context,
            async scope =>
            {
                var changed = await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE shop_session SET revoked_at=now(),updated_at=now()
                    WHERE org_id={scope.OrgId} AND id={Id} AND revoked_at IS NULL
                    """,
                    ct
                );
                return new Outcome<bool>(
                    true,
                    changed == 0 ? null : new AuditDetails(new JsonObject { ["accountId"] = Account.ToString() })
                );
            },
            ct
        );
}
