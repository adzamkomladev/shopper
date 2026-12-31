using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Setup;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Verification;

public sealed record SignupForm(string? Name, string? Email, string? ShopName, string? ShopCode, string? Offer = "cloud");

public sealed record Candidate(string Name, string Email, string ShopName, string ShopCode, string Offer);

public sealed record RegisteredOwner(Identity Identity, bool Box);

/// <summary>V1 keeps a registration's audit and two workflow runs separate from the shop they may become.</summary>
public sealed class Registration(CommandRunner commands, NpgsqlDataSource source, PublicSite site)
{
    public Task StartAsync(SignupForm form, string version, CancellationToken ct)
    {
        var (name, email, shop, code, _) = Validate(form);
        var id = Guid.CreateVersion7();
        var digest = Digest(site.Token("registration", id));
        return commands.RunAsync(
            "auth.registration.start",
            new CommandContext(id, version),
            async scope =>
            {
                scope.Registration = true;
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO registration_request (id, name, email, shop_name, shop_code, offer, verification_digest, expires_at)
                    VALUES ({id}, {name}, {email}, {shop}, {code}, {form.Offer}, {digest}, now() + interval '24 hours')
                    """,
                    ct
                );
                foreach (var (kind, key) in Cases(id))
                {
                    await scope.ClaimAsync(key, kind, ct);
                    scope.Stage(new CaseMoved(id, kind, id, key, false));
                }
                scope.Stage(new VerificationRequested(id, id));
                return new Outcome<bool>(true, About(id));
            },
            ct
        );
    }

    public async Task<Candidate?> PreviewAsync(Guid id, string? token, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await ReadAsync(db, id, token, ct);
    }

    /// <summary>The POST proves email possession. Opening the link in a mail scanner cannot spend it.</summary>
    public async Task<RegisteredOwner?> CompleteAsync(
        Guid id,
        string? token,
        string? password,
        string? code,
        string version,
        CancellationToken ct
    )
    {
        if (await PreviewAsync(id, token, ct) is null)
            return null;
        if (password is not { Length: >= 12 and <= 128 })
            throw new RuleException("PASSWORD_INVALID", "Choose a password with 12 to 128 characters.");
        var hash = PasswordHash.Create(password);
        return await commands.RunAsync<RegisteredOwner?>(
            "auth.registration.complete",
            new CommandContext(id, version),
            async scope =>
            {
                scope.Registration = true;
                if (await ReadAsync(scope.Db, id, token, ct) is not { } person)
                    return new Outcome<RegisteredOwner?>(null, null);
                var slug = ShopCode(code ?? person.ShopCode);
                var box = person.Offer == "box";
                await scope.AuditAsync("auth.registration.verify", About(id), ct);
                var owner = await Provision.CreateAsync(scope, person with { ShopCode = slug }, hash, ct);
                var result = new JsonObject
                {
                    ["orgId"] = id.ToString(),
                    ["shopCode"] = slug,
                    ["email"] = person.Email,
                };
                await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE registration_request SET verified_at=coalesce(verified_at, now()), completed_at=now(),
                        shop_code={slug}, result={result}, updated_at=now() WHERE id={id}
                    """,
                    ct
                );
                foreach (var (kind, key) in Cases(id))
                    if (await scope.OwnedAsync(key, kind, ct) == "waiting")
                        scope.Stage(new CaseMoved(id, kind, id, key, true));
                return new Outcome<RegisteredOwner?>(new RegisteredOwner(owner, box), About(id));
            },
            ct
        );
    }

    private static Task<Candidate?> ReadAsync(NpgsqlConnection db, Guid id, string? token, CancellationToken ct) =>
        db.FirstAsync(
            $"""
            SELECT name, email, shop_name, shop_code, offer FROM registration_request
            WHERE id={id} AND verification_digest={Digest(token ?? "")} AND expires_at>now() AND completed_at IS NULL
            """,
            r => new Candidate(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)),
            ct
        );

    private static (string Kind, string Key)[] Cases(Guid id) =>
        [("auth.registration", id.ToString()), ("onboarding.registration", $"onboarding-{id}")];

    private static AuditDetails About(Guid id) => new(new JsonObject { ["registrationId"] = id.ToString() });

    private static string Digest(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    internal static Candidate Validate(SignupForm form)
    {
        var email = form.Email?.Trim().ToLowerInvariant();
        if (email is not { Length: <= 254 } || !MailAddress.TryCreate(email, out var address) || address.Address != email)
            throw new RuleException("EMAIL_INVALID", "Enter your email address.");
        var name = form.Name?.Trim();
        var shop = form.ShopName?.Trim();
        if (name is not { Length: > 0 and <= 120 } || shop is not { Length: > 0 and <= 120 })
            throw new RuleException("NAME_INVALID", "Enter your name and the shop’s name.");
        if (form.Offer is not ("cloud" or "box"))
            throw new RuleException("OFFER_INVALID", "Choose Cloud or Box.");
        var code = ShopCode(form.ShopCode);
        return new(name, email, shop, code, form.Offer);
    }

    private static string ShopCode(string? value)
    {
        var code = value?.Trim().ToLowerInvariant();
        if (
            code is not { Length: >= 2 and <= 80 } or "account"
            || code.Split('-').Any(s => s.Length == 0 || !s.All(char.IsAsciiLetterOrDigit))
        )
            throw new RuleException("CODE_INVALID", "Use 2 to 80 letters or digits, with a single dash between words.");
        return code;
    }
}
