using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Domain.Audit;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>T06: the running box records a v1 sign-in its backup lost, but only from what this shop's key signed.</summary>
public sealed partial class SessionGrantTests
{
    private const string Key = "5f0c7a6be2d14c0f9a3b8e7d6c5b4a39281706f5e4d3c2b1a09f8e7d6c5b4a39";
    private static readonly JsonNode Signed = Golden.Data["session"]!;
    private static readonly string Id = Signed["id"]!.GetValue<string>();

    [Fact]
    public async Task A_lost_sign_in_is_recorded_once_from_whichever_request_comes_first()
    {
        await using var shop = await GrantedShop.OpenAsync();
        var grant = SignedGrant.Sign(Key, shop.Claims());
        Assert.Equal("accepted", await shop.PushAsync(grant));
        Assert.Equal("accepted", await shop.PushAsync(grant));
        Assert.Equal("1", await shop.RestoredAsync());
        Assert.Equal("1", await shop.Database.OneAsync("SELECT count(*) FROM sale"));

        var (org, some) = (Shop.Register.OrgId, Guid.CreateVersion7());
        var paid = new AccountPayment(org, Guid.Parse(Id), OfflineRegister.Noon, some, some, some, "cash", 10_000, null);
        (string Path, JsonObject Body)[] requests =
        [
            ("sessions", new JsonObject { ["proof"] = Golden.Proof }),
            ("stock", Typed(new StockUpload(some, Golden.Proof, JsonSerializer.SerializeToElement("nothing")))),
            (
                "accounts/payments",
                Typed(new AccountPaymentUpload(some, Golden.Proof, new(1, AccountPaymentEvent.Recorded, paid)))
            ),
        ];
        foreach (var (path, body) in requests)
        {
            await shop.LoseAsync();
            body["grant"] = grant;
            var answer = await shop.Till.PostAsync($"/api/sync/{path}", body, mustSucceed: path == "sessions");
            Assert.True(await shop.SessionsAsync() == "1", $"{path}: {answer.ToJsonString()}");
        }
        // An offline session names the lost one as its parent.
        await shop.LoseAsync();
        var proof = OfflineRegister.ProofOf(Guid.CreateVersion7());
        Assert.False(await AdoptAsync(grant[..^1] + (grant[^1] == '0' ? '1' : '0')));
        Assert.Equal("0", await shop.SessionsAsync());
        Assert.True(await AdoptAsync(grant));
        Assert.Equal("1", await shop.SessionsAsync());

        async Task<bool> AdoptAsync(string signed)
        {
            var body = new JsonObject { ["proof"] = proof, ["offline"] = OfflineRegister.Session() };
            body["grant"] = signed;
            return (await shop.Till.PostAsync("/api/sync/sessions", body))["adopted"]!.GetValue<bool>();
        }
    }

    [Fact]
    public async Task A_grant_that_was_not_signed_for_this_register_and_proof_records_nothing()
    {
        await using var shop = await GrantedShop.OpenAsync();
        var good = SignedGrant.Sign(Key, shop.Claims());
        var cut = good.LastIndexOf('.');
        var other = Guid.CreateVersion7().ToString();
        (string Why, string Grant)[] bad =
        [
            ("another key", SignedGrant.Sign(new string('0', 64), shop.Claims())),
            ("changed after signing", SignedGrant.Sign(Key, shop.Claims("roleName", "Owner"))[..cut] + good[cut..]),
            ("no signature", good[..cut]),
            ("empty signature", good[..(cut + 1)]),
            ("short signature", good[..^2]),
            ("not hex", good[..^2] + "zz"),
            ("not base64", $"***{good[cut..]}"),
            ("empty", ""),
            ("a dot", "."),
            ("too long", new string('a', 5_000) + good[cut..]),
            ("signed, not claims", SignedGrant.Sign(Key, "[]")),
            ("signed, no claims", SignedGrant.Sign(Key, "null")),
            ("signed, not JSON", SignedGrant.Sign(Key, "hello")),
            ("another shop", SignedGrant.Sign(Key, shop.Claims("orgId", other))),
            ("another register", SignedGrant.Sign(Key, shop.Claims("deviceId", other))),
            ("another branch", SignedGrant.Sign(Key, shop.Claims("branchId", other))),
            ("another proof", SignedGrant.Sign(Key, shop.Claims("tokenHash", CanonicalJson.Sha256("another")))),
            ("another role", SignedGrant.Sign(Key, shop.Claims("roleId", other))),
            ("nobody here", SignedGrant.Sign(Key, shop.Claims("userId", other))),
        ];
        foreach (var (why, grant) in bad)
        {
            Assert.True(await shop.PushAsync(grant) == "INVALID_SESSION", why);
            Assert.True(await shop.SessionsAsync() == "0", why);
        }
        Assert.Equal("INVALID_SESSION", await shop.PushAsync(good, "not the proof"));
        await shop.Database.RunAsync("DELETE FROM session_key");
        Assert.Equal("INVALID_SESSION", await shop.PushAsync(good));
        Assert.Equal("0", await shop.SessionsAsync());
        Assert.Equal("0", await shop.RestoredAsync());
    }

    [Fact]
    public async Task A_restored_sign_in_carries_no_more_than_the_member_may_do_and_never_undoes_a_revocation()
    {
        await using var shop = await GrantedShop.OpenAsync();
        var grant = SignedGrant.Sign(Key, shop.Claims());
        await shop.Database.RevokeAsync("sale.discount");
        await shop.Database.RunAsync("UPDATE member SET deactivated_at = '2026-10-15T12:30:00Z'");
        Assert.Equal("accepted", await shop.PushAsync(grant));
        Assert.Equal(
            "f|t|12:30",
            await shop.Database.OneAsync(
                $"""
                SELECT concat_ws('|', permissions ? 'sale.discount', permissions ? 'sale.create',
                  to_char(expires_at AT TIME ZONE 'UTC', 'HH24:MI')) FROM cashier_session WHERE id = '{Id}'
                """
            )
        );
        await shop.Database.RunAsync("UPDATE cashier_session SET revoked_at = now()");
        Assert.Equal("INVALID_SESSION", await shop.PushAsync(grant, sale: 1));

        await shop.LoseAsync();
        await shop.Database.RunAsync("UPDATE member SET deactivated_at = '2020-01-01T00:00:00Z'");
        Assert.Equal("INVALID_SESSION", await shop.PushAsync(grant, sale: 1));
        Assert.Equal("0", await shop.SessionsAsync());
    }

    private static JsonObject Typed(RegisterUpload upload) =>
        JsonSerializer.SerializeToNode(upload, upload.GetType(), ContractsJson.Default.Options)!.AsObject();

    /// <summary>v1's golden shop with a known signing key, from a backup without the golden day's sign-in.</summary>
    private sealed record GrantedShop(Database Database, Box Box, string Role) : IAsyncDisposable
    {
        public OfflineRegister Till { get; } = new(Box);

        public static async Task<GrantedShop> OpenAsync()
        {
            var database = await Database.BeforeTradingAsync();
            var role = await database.OneAsync($"SELECT role_id FROM cashier_session WHERE id = '{Id}'");
            await database.RunAsync(
                $"""
                INSERT INTO session_key (org_id, key) SELECT id, '{Key}' FROM org
                ON CONFLICT (org_id) DO UPDATE SET key = excluded.key
                """
            );
            var shop = new GrantedShop(database, await Box.StartAsync(database), role);
            await shop.LoseAsync();
            return shop;
        }

        public Task LoseAsync() =>
            Database.RunAsync(
                "SET session_replication_role = replica; DELETE FROM cashier_session; RESET session_replication_role"
            );

        public JsonObject Claims(string? changed = null, string? value = null)
        {
            var claims = new JsonObject { ["roleId"] = Role, ["tokenHash"] = CanonicalJson.Sha256(Golden.Proof) };
            foreach (var name in "id orgId deviceId branchId userId roleName issuedAt expiresAt permissions".Split(' '))
                claims[name] = Signed[name]!.DeepClone();
            if (changed is not null)
                claims[changed] = value;
            return claims;
        }

        /// <returns>"accepted", or the code the sale was refused with.</returns>
        public async Task<string> PushAsync(string grant, string? proof = null, int sale = 0)
        {
            var sold = Golden.Sales[sale].Raw["event"]!.DeepClone();
            var body = new JsonObject
            {
                ["requestId"] = Guid.CreateVersion7().ToString(),
                ["protocol"] = Protocol.Version,
                ["receiptLastUsed"] = 0,
                ["events"] = new JsonArray(sold),
                ["proofs"] = new JsonArray(
                    new JsonObject
                    {
                        ["sessionId"] = Id,
                        ["proof"] = proof ?? Golden.Proof,
                        ["grant"] = grant,
                    }
                ),
            };
            var answer = await Till.PostAsync("/api/sync/push", body);
            return answer["accepted"]!.AsArray().Count == 1 ? "accepted" : answer["rejected"]![0]!["code"]!.GetValue<string>();
        }

        public Task<string> SessionsAsync() => Database.OneAsync($"SELECT count(*) FROM cashier_session WHERE id = '{Id}'");

        public Task<string> RestoredAsync() =>
            Database.OneAsync($"SELECT count(*) FROM audit_log WHERE command = 'cashier.session.restore' AND entity_id = '{Id}'");

        public async ValueTask DisposeAsync()
        {
            await Box.DisposeAsync();
            await Database.DisposeAsync();
        }
    }
}
