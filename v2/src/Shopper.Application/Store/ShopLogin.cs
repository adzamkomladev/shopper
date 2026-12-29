using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Shopper.Application.Verification;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Domain.Customers;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Store;

public sealed record TextService(Uri Address, string? Sender, string? Key)
{
    public bool Ready => Sender is { Length: > 0 } && Key is { Length: > 0 };
}

/// <summary>V1's texted code and 30-day shopper session are separate from staff authentication.</summary>
public sealed class ShopLogin(CommandRunner commands, PublicSite site, TextService texts)
{
    public bool Ready => site.LinkSecret is { Length: >= 32 } && texts.Ready;

    public Task<Guid> StartAsync(CommandContext context, string? input, CancellationToken ct)
    {
        if (!Ready)
            throw Missing();
        var phone = CustomerFields.NormalPhone(input) ?? throw new RuleException("PHONE", "Enter a Ghana phone number.");
        return commands.RunAsync(
            "shop.login.start",
            context,
            async scope =>
            {
                if (
                    await scope.Db.FirstAsync(
                        $"""
                        SELECT count(*) FROM shop_login WHERE org_id={scope.OrgId} AND phone={phone}
                          AND created_at>now()-interval '1 hour'
                        """,
                        r => r.GetInt64(0),
                        ct
                    ) >= 5
                )
                    throw new RuleException("TOO_MANY", "Too many codes for this number. Try again in an hour.");
                await LimitAsync(scope, ct);
                var id = Guid.CreateVersion7();
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO shop_login(id,org_id,phone,otp_digest,expires_at)
                    VALUES ({id},{scope.OrgId},{phone},{Digest(id, Code(id, 1))},now()+interval '10 minutes')
                    """,
                    ct
                );
                scope.Stage(new ShopCodeRequested(scope.OrgId, id, 1));
                return new Outcome<Guid>(id, About(id));
            },
            ct
        );
    }

    public Task ResendAsync(CommandContext context, Guid id, CancellationToken ct)
    {
        if (!Ready)
            throw Missing();
        return commands.RunAsync(
            "shop.login.resend",
            context,
            async scope =>
            {
                var sends = await scope.Db.FirstAsync(
                    $"""
                    SELECT sends FROM shop_login WHERE org_id={scope.OrgId} AND id={id} AND verified_at IS NULL
                      AND attempts<5 AND sends<3
                    """,
                    r => r.GetInt32(0),
                    ct
                );
                if (sends == 0)
                    throw new RuleException("CLOSED", "No more codes can be sent. Start a new sign-in.");
                await LimitAsync(scope, ct);
                var next = sends + 1;
                await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE shop_login SET otp_digest={Digest(id, Code(id, next))},sends={next},
                      expires_at=now()+interval '10 minutes',updated_at=now() WHERE org_id={scope.OrgId} AND id={id}
                    """,
                    ct
                );
                scope.Stage(new ShopCodeRequested(scope.OrgId, id, next));
                return new Outcome<bool>(true, About(id));
            },
            ct
        );
    }

    // A different phone or IP still spends the same shop's SMS credit. Both sends take the org lock.
    private static async Task LimitAsync(CommandScope scope, CancellationToken ct)
    {
        var sent = await scope.Db.FirstAsync(
            $"""
            SELECT coalesce(sum(sends),0) FROM shop_login
            WHERE org_id={scope.OrgId} AND updated_at>now()-interval '1 hour'
            """,
            r => r.GetInt64(0),
            ct
        );
        if (sent >= 100)
            throw new RuleException("TOO_MANY", "This shop has sent too many codes. Try again in an hour.");
    }

    public async Task<string> VerifyAsync(CommandContext context, Guid id, string? code, CancellationToken ct)
    {
        if (!Ready)
            throw Missing();
        if (code is not { Length: 6 } || !code.All(char.IsAsciiDigit))
            throw new RuleException("CODE", "Type the six digits sent to your phone.");
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var left = await commands.RunAsync(
            "shop.login.verify",
            context,
            async scope =>
            {
                var row = await scope.Db.FirstAsync(
                    $"""
                    SELECT phone,attempts,otp_digest FROM shop_login WHERE org_id={scope.OrgId} AND id={id}
                      AND verified_at IS NULL AND expires_at>now() AND attempts<5
                    """,
                    r => new
                    {
                        Phone = r.GetString(0),
                        Attempts = r.GetInt32(1),
                        Digest = r.Text(2),
                    },
                    ct
                ) ?? throw new RuleException("EXPIRED", "That code has expired or been used. Start a new sign-in.");
                if (row.Digest != Digest(id, code))
                {
                    await scope.Db.ExecuteAsync(
                        $"UPDATE shop_login SET attempts=attempts+1,updated_at=now() WHERE org_id={scope.OrgId} AND id={id}",
                        ct
                    );
                    return new Outcome<int>(4 - row.Attempts, About(id));
                }
                await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE shop_login SET verified_at=now(),otp_digest=NULL,updated_at=now() WHERE org_id={scope.OrgId} AND id={id}
                    """,
                    ct
                );
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO shop_account (org_id,phone) VALUES ({scope.OrgId},{row.Phone}) ON CONFLICT (org_id,phone) DO NOTHING
                    """,
                    ct
                );
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO shop_session(org_id,account_id,token_digest,expires_at)
                    SELECT org_id,id,{CanonicalJson.Sha256(token)},now()+interval '30 days' FROM shop_account
                    WHERE org_id={scope.OrgId} AND phone={row.Phone}
                    """,
                    ct
                );
                return new Outcome<int>(-1, About(id));
            },
            ct
        );
        // Return a failed guess only after its counter has committed.
        if (left >= 0)
            throw new RuleException(
                "CODE",
                left == 0 ? "No more tries. Start a new sign-in." : $"That code is incorrect. Attempts left: {left}."
            );
        return token;
    }

    public string Code(Guid id, int send)
    {
        var prefix = site.Token("shop-code", id, send.ToString(CultureInfo.InvariantCulture)).AsSpan(0, 8);
        return (uint.Parse(prefix, NumberStyles.HexNumber, CultureInfo.InvariantCulture) % 1_000_000).ToString(
            "D6",
            CultureInfo.InvariantCulture
        );
    }

    private string Digest(Guid id, string code) => site.Token("shop-otp", id, code);

    private static RuleException Missing() => new("NOT_FOUND", "Phone sign-in is unavailable.");

    private static AuditDetails About(Guid id) =>
        new(new JsonObject { ["loginId"] = id.ToString() }) { Entity = "shop_login", EntityId = id };
}
