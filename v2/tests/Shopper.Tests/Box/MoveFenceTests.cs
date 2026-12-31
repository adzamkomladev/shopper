using System.Net;
using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>T12: a transfer freezes the source until the signed relocation is delivered.</summary>
public sealed class MoveFenceTests
{
    [Theory]
    [InlineData("cloud_move", "sealing", false)]
    [InlineData("cloud_move", "importing", false)]
    [InlineData("cloud_move", "moved", true)]
    [InlineData("box_move", "open", false)]
    [InlineData("box_move", "claimed", false)]
    [InlineData("box_move", "archived", true)]
    public async Task Moving_handshake_never_issues_numbers_and_returns_only_a_ready_relocation(
        string table,
        string status,
        bool delivered
    )
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        var device = register.Scope.DeviceId;
        var message = "{\"upstream\":\"https://destination.example.test\",\"code\":\"test-code\"}";
        var relocation =
            delivered || table == "box_move"
                ? new JsonObject { [device.ToString()] = new JsonObject { ["message"] = message } }
                : new JsonObject();
        var columns = table == "cloud_move" ? "cloud_url" : "export_job_id";
        var value = table == "cloud_move" ? "'https://destination.example.test'" : $"'{Guid.CreateVersion7()}'";
        await db.RunAsync(
            $"INSERT INTO {table}(org_id,status,{columns},relocations) VALUES ('{register.Scope.OrgId}','{status}',{value},'{relocation.ToJsonString()}')"
        );
        var before = await db.OneAsync("SELECT count(*) FROM receipt_block");
        await using var box = await Box.StartAsync(db);
        var response = await box.SendAsync(
            HttpMethod.Post,
            "/api/sync/handshake",
            new HandshakeRequest(Guid.CreateVersion7(), "test", Protocol.Version, 1500),
            register
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Null(body["receipts"]);
        Assert.Equal(before, await db.OneAsync("SELECT count(*) FROM receipt_block"));
        if (delivered)
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(message), body["relocation"]));
        else
            Assert.Null(body["relocation"]);
    }

    [Theory]
    [InlineData("cloud_move", "importing")]
    [InlineData("box_move", "archived")]
    public async Task A_moving_source_refuses_pending_register_writes(string table, string status)
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        var columns = table == "cloud_move" ? "cloud_url" : "export_job_id";
        var value = table == "cloud_move" ? "'https://destination.example.test'" : $"'{Guid.CreateVersion7()}'";
        await db.RunAsync($"INSERT INTO {table}(org_id,status,{columns}) VALUES ('{register.Scope.OrgId}','{status}',{value})");
        await using var box = await Box.StartAsync(db);
        var before = await db.OneAsync("SELECT count(*) FROM receipt_block");
        var response = await box.SendAsync(
            HttpMethod.Post,
            "/api/sync/push",
            new PushRequest(Guid.CreateVersion7(), Protocol.Version, [], [], 1500),
            register
        );
        Assert.Equal((HttpStatusCode)423, response.StatusCode);
        Assert.Equal(before, await db.OneAsync("SELECT count(*) FROM receipt_block"));
    }
}
