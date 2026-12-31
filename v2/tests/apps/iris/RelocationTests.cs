using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Shopper.Domain.Audit;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>T12: the destination grants the same device one credential for its imported code.</summary>
public sealed class RelocationTests
{
    [Fact]
    public async Task A_register_waits_for_import_then_claims_once_without_exposing_its_code_in_audit()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        var org = register.Scope.OrgId;
        var device = register.Scope.DeviceId;
        var code = new string('a', 64);
        var codes = new JsonObject
        {
            [device.ToString()] = new JsonObject
            {
                ["codeHash"] = CanonicalJson.Sha256(code),
                ["expiresAt"] = DateTimeOffset.UtcNow.AddHours(1).ToString("O"),
                ["usedAt"] = null,
            },
        };
        await db.RunAsync(
            $"INSERT INTO archive_import(org_id,status,licence_id,manifest,signature,relocations) VALUES ('{org}','importing','{Guid.CreateVersion7()}','{{}}','test','{codes.ToJsonString()}')"
        );
        await db.RunAsync($"DELETE FROM device_credential WHERE org_id='{org}' AND device_id='{device}'");
        await using var box = await Box.StartAsync(db);
        async Task<HttpResponseMessage> Claim(string supplied) =>
            await box.Http.PostAsync(
                "/devices/relocate",
                new StringContent(
                    $$"""{"orgId":"{{org}}","deviceId":"{{device}}","code":"{{supplied}}"}""",
                    Encoding.UTF8,
                    "application/json"
                )
            );

        Assert.Equal(HttpStatusCode.Conflict, (await Claim(code)).StatusCode);
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM device_credential"));
        await db.RunAsync("UPDATE archive_import SET status='ready'");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Claim(new string('b', 64))).StatusCode);
        var response = await Claim(code);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal(device.ToString(), body["deviceId"]!.GetValue<string>());
        Assert.Equal(register.Scope.BranchId.ToString(), body["branchId"]!.GetValue<string>());
        Assert.Equal(register.Scope.StoreId.ToString(), body["storeId"]!.GetValue<string>());
        Assert.Equal(register.Codes.BranchCode, body["receiptCodes"]!["branchCode"]!.GetValue<string>());
        Assert.Equal(register.Codes.DeviceCode, body["receiptCodes"]!["deviceCode"]!.GetValue<string>());
        var token = body["deviceToken"]!.GetValue<string>();
        Assert.Equal(CanonicalJson.Sha256(token), await db.OneAsync("SELECT token_hash FROM device_credential"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Claim(code)).StatusCode);
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM device_credential"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM audit_log WHERE command='device.relocate'"));
        Assert.DoesNotContain(code, await db.OneAsync("SELECT payload::text FROM audit_log WHERE command='device.relocate'"));
    }
}
