using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NSec.Cryptography;
using Shopper.Desktop.Registers;
using Shopper.Domain.Audit;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class RelocationWindowTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Till_claims_only_a_genuine_move_and_keeps_its_local_store(bool tampered, bool boxMove)
    {
        await using var source = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(source);
        await using var original = await Box.StartAsync(source);
        var till = await TestTill.EnrolAsync(original, source, shop);
        var cashier = await till.ReadyAsync();
        await original.KillAsync();
        await till.SellAsync(cashier, "6034000120024", 700000);
        var before = till.Till.Register;
        var localCount = await till.OneAsync("SELECT count(*) FROM shift");
        var folder = await till.LeaveAsync();
        await using var destination = await source.CloneAsync();
        // The v1 archive omits device credentials and cashier session token hashes.
        await destination.RunAsync("DELETE FROM device_credential; UPDATE cashier_session SET token_hash=DEFAULT");
        await using var other = await Box.StartAsync(destination);
        using var key = new Key(SignatureAlgorithm.Ed25519);
        var issuer = JsonSerializer.Serialize(
            new
            {
                kty = "OKP",
                crv = "Ed25519",
                x = Base64Url.EncodeToString(key.PublicKey.Export(KeyBlobFormat.RawPublicKey)),
            }
        );
        var previous = Environment.GetEnvironmentVariable("SHOPPER_RELOCATION_ISSUER");
        Environment.SetEnvironmentVariable("SHOPPER_RELOCATION_ISSUER", issuer);
        try
        {
            var code = new string('a', 64);
            var expiry = DateTimeOffset.UtcNow.AddHours(1).ToString("O");
            var upstream = other.Address.ToString();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(
                new[] { "reloc/1", before.OrgId.ToString(), before.DeviceId.ToString(), upstream, code, expiry }
            );
            var signature = Base64Url.EncodeToString(SignatureAlgorithm.Ed25519.Sign(key, bytes));
            var message = new JsonObject
            {
                ["format"] = "reloc/1",
                ["orgId"] = before.OrgId.ToString(),
                ["deviceId"] = before.DeviceId.ToString(),
                ["upstream"] = upstream,
                ["code"] = tampered ? new string('b', 64) : code,
                ["expiresAt"] = expiry,
                ["signature"] = signature,
            };
            var moves = new JsonObject { [before.DeviceId.ToString()] = new JsonObject { ["message"] = message.ToJsonString() } };
            var codes = new JsonObject
            {
                [before.DeviceId.ToString()] = new JsonObject
                {
                    ["codeHash"] = CanonicalJson.Sha256(code),
                    ["expiresAt"] = expiry,
                    ["usedAt"] = null,
                },
            };
            await destination.RunAsync(
                $"INSERT INTO archive_import(org_id,status,licence_id,manifest,signature,relocations) VALUES ('{before.OrgId}','ready','{Guid.CreateVersion7()}','{{}}','test','{codes.ToJsonString()}')"
            );
            if (boxMove)
                await source.RunAsync(
                    $"INSERT INTO box_move(org_id,status,export_job_id,relocations) VALUES ('{before.OrgId}','archived','{Guid.CreateVersion7()}','{moves.ToJsonString()}')"
                );
            else
                await source.RunAsync(
                    $"INSERT INTO cloud_move(org_id,status,cloud_url,relocations) VALUES ('{before.OrgId}','moved','{upstream}','{moves.ToJsonString()}')"
                );
            await original.StartAsync();
            var reopened = await TestTill.OpenAsync(folder);
            var refusal = await Assert.ThrowsAsync<ServerRefused>(() => reopened.Till.SyncOnceAsync());
            Assert.Equal(tampered ? "MOVING" : "MOVED", refusal.Code);
            await reopened.LeaveAsync();
            using var home = RegisterHome.Take(folder)!;
            var after = home.Read()!;
            Assert.Equal(tampered ? before.Server : other.Address, after.Server);
            Assert.Equal(before.DeviceId, after.DeviceId);
            Assert.Equal(tampered, before.Secrets.SequenceEqual(after.Secrets));
            home.Dispose();
            var again = await TestTill.OpenAsync(folder);
            Assert.Equal(localCount, await again.OneAsync("SELECT count(*) FROM shift"));
            if (!tampered)
            {
                await again.Till.SyncOnceAsync();
                await again.Till.SyncOnceAsync();
                Assert.True(
                    again.Till.Status.Blocked == 0,
                    string.Join(", ", await again.RowsAsync("SELECT blocked_reason FROM outbox WHERE blocked_reason IS NOT NULL"))
                );
                Assert.Equal("1", await destination.OneAsync("SELECT count(*) FROM sale"));
                Assert.Equal("0", await destination.OneAsync("SELECT sum(amount) FROM journal_line"));
            }
            await again.LeaveAsync();
        }
        finally
        {
            Environment.SetEnvironmentVariable("SHOPPER_RELOCATION_ISSUER", previous);
            Directory.Delete(folder, recursive: true);
        }
    }
}
