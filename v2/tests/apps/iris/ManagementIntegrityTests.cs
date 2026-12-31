using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementIntegrityTests
{
    [Fact]
    public async Task Verify_all_checks_shop_and_device_streams_and_detects_a_missing_anchored_tail()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        var org = Guid.Parse(await db.OneAsync("SELECT id FROM org"));
        var stream = Guid.Parse(await db.OneAsync("SELECT id FROM device"));
        var entry = new AuditEntry
        {
            Id = Guid.CreateVersion7(),
            OrgId = org,
            AppVersion = "test",
            Command = "fixture",
            Payload = new JsonObject(),
            ChainSeq = 1,
            PrevHash = AuditEntry.Genesis,
            CreatedAt = IsoTime.Truncate(DateTimeOffset.UtcNow),
        };
        var payload = "{}";
        await db.RunAsync(
            $"""
            INSERT INTO device_audit(id,org_id,stream_id,command,app_version,payload,chain_seq,prev_hash,hash,created_at)
            VALUES('{entry.Id}','{org}','{stream}','fixture','test','{payload}',1,'{entry.PrevHash}','{entry.Hash()}','{entry.CreatedAt:O}');
            """
        );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var view = await client.DeskAsync("integrity", "", "", 0, owner.Token);
        var verify = Assert.Single(view.Actions, action => action.Key == "verify");
        Assert.Empty(verify.Fields);
        var count = await db.OneAsync("SELECT count(*) FROM audit_log");
        var request = new DeskEdit("integrity", "verify", Guid.CreateVersion7(), "", "", new());
        var result = await client.SubmitAsync(request, owner.Token);
        Assert.Matches(@"(?i)verified \d+ entries across 2 audit streams", result.Message);
        Assert.Equal(count, await db.OneAsync("SELECT count(*) FROM audit_log"));
        await db.RunAsync(
            $"""
            INSERT INTO audit_anchor(org_id,day,stream,chain_seq,hash)
            VALUES('{org}',CURRENT_DATE,'{stream}',2,'{new string('a', 64)}');
            """
        );
        var failure = await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("integrity", "verify", Guid.CreateVersion7(), "", "", new()), owner.Token)
        );
        Assert.Contains("anchor", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(stream.ToString(), failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task Verify_all_finds_bad_device_hash_outside_selected_day(string payload)
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        var org = await db.OneAsync("SELECT id FROM org");
        var stream = await db.OneAsync("SELECT id FROM device");
        await db.RunAsync(
            $"""
            INSERT INTO device_audit(org_id,stream_id,command,app_version,payload,chain_seq,prev_hash,hash,created_at)
            VALUES('{org}','{stream}','fixture','test','{payload}'::jsonb,1,'{AuditEntry.Genesis}','{new string(
                'a',
                64
            )}',now()-interval '2 days');
            """
        );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var today = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
        var view = await client.DeskAsync("integrity", "", today, 0, owner.Token);
        Assert.Single(view.Actions, action => action.Key == "verify");
        var failure = await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("integrity", "verify", Guid.CreateVersion7(), "", "", new()), owner.Token)
        );
        Assert.Contains("hash", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(stream, failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1", failure.Message);
    }
}
