using System.Text.Json.Nodes;
using Shopper.Application.Access;
using Shopper.Application.Reports;
using Shopper.Application.Verification;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Setup;

/// <summary>First owner of a new standalone installation. Restoring a shop uses the archive instead.</summary>
public static class Standalone
{
    public static async Task CreateAsync(
        CommandRunner commands,
        SignupForm form,
        string? password,
        string? pin,
        string version,
        CancellationToken ct
    )
    {
        if (commands.Hosted)
            throw new RuleException("FORBIDDEN", "Use registration on the hosted service.");
        var owner = Registration.Validate(form);
        var (passwordHash, pinHash) = Credentials(password, pin);
        // Transfers and relay publication must address the same shop as the hosted purchase.
        var org = commands.Licence?.RequireActive().Organization ?? Guid.CreateVersion7();
        await commands.RunAsync<bool>(
            "org.provision",
            new CommandContext(org, version),
            async scope =>
            {
                // Unlicensed setup attempts can have distinct org IDs. Serialize the empty-database check.
                await scope.Db.ExecuteAsync($"LOCK TABLE org IN SHARE ROW EXCLUSIVE MODE", ct);
                if (await scope.Db.FirstAsync($"SELECT true FROM org LIMIT 1", r => r.GetBoolean(0), ct))
                    throw new RuleException("CONFLICT", "This installation already has a shop. Sign in with its existing owner.");
                await scope.Db.ExecuteAsync($"INSERT INTO org(id,name,slug) VALUES({org},{owner.ShopName},{owner.ShopCode})", ct);
                await Provision.DefaultsAsync(scope, ct);
                var roles = await Roles.SeedAsync(scope, ct);
                var id = await Provision.MemberAsync(scope, owner.Name, owner.Email, roles["superadmin"], passwordHash, ct);
                await scope.Db.ExecuteAsync($"INSERT INTO cashier_pin(org_id,user_id,pin_hash) VALUES({org},{id},{pinHash})", ct);
                var store = Guid.CreateVersion7();
                await scope.Db.ExecuteAsync($"INSERT INTO store(id,org_id,name) VALUES({store},{org},{owner.ShopName})", ct);
                await scope.Db.ExecuteAsync(
                    $"INSERT INTO branch(org_id,store_id,name) VALUES({org},{store},{owner.ShopName})",
                    ct
                );
                await StoreDays.QueueAsync(scope, store, Accra.Day(DateTimeOffset.UtcNow), ct);
                return new(
                    true,
                    new AuditDetails(new JsonObject { ["ownerId"] = id.ToString(), ["storeId"] = store.ToString() })
                );
            },
            ct
        );
    }

    internal static (string Password, string Pin) Credentials(string? password, string? pin)
    {
        if (password is not { Length: >= 12 and <= 128 } || string.IsNullOrWhiteSpace(password))
            throw new RuleException("PASSWORD_INVALID", "Choose a password with 12 to 128 characters.");
        if (pin is not { Length: >= 4 and <= 6 } || !pin.All(char.IsAsciiDigit))
            throw new RuleException("PIN_INVALID", "Use four to six digits for your PIN.");
        var passwordHash = PasswordHash.Create(password);
        var pinHash = PasswordHash.Create(pin);
        return (passwordHash, pinHash);
    }
}
