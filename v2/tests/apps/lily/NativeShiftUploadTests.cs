using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Shifts;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>What the box takes from a till's Z and what it refuses, and that a restored box hears of it again.</summary>
public sealed class NativeShiftUploadTests
{
    [Fact]
    public async Task The_z_that_v1_recorded_reads_back_the_same_and_adds_up()
    {
        var recorded = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(Golden.Folder, "closing.json")))!;
        var report = recorded.Deserialize(DomainJson.Default.ZReport)!;
        report.Check();
        Assert.True(JsonNode.DeepEquals(recorded, JsonSerializer.SerializeToNode(report, DomainJson.Default.ZReport)));
    }

    [Fact]
    public async Task A_forged_z_is_refused_and_the_true_one_is_still_taken()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await using var other = await TestTill.EnrolAsync(box, database, shop, "Till 3");
        var (cashier, report) = await CloseAsync(till, await till.ReadyAsync());

        Assert.Equal("INVALID_SESSION", await SendAsync(till, _ => { }, "not the proof"));
        Assert.Equal("SCOPE", await SendAsync(other, _ => { }));
        Assert.Equal("SCOPE", await SendAsync(till, e => e["shift"]!["orgId"] = Guid.CreateVersion7().ToString()));
        Assert.Equal("INVALID_SESSION", await SendAsync(till, e => Z(e)["closedBy"] = Guid.CreateVersion7().ToString()));
        Assert.Equal("INVALID_EVENT", await SendAsync(till, e => Z(e)["extra"] = 1));
        Assert.Equal("INVALID_EVENT", await SendAsync(till, e => e["v"] = 9));
        Assert.Equal("INVALID_EVENT", await SendAsync(till, e => Z(e)["tenders"]![0] = null));
        Assert.Equal("SHIFT_MISMATCH", await SendAsync(till, e => Z(e)["cash"]!["expected"] = 1));
        Assert.Equal("SHIFT_MISMATCH", await SendAsync(till, e => Z(e)["declared"]!["cash"] = 1));
        Assert.Equal("SHIFT_MISMATCH", await SendAsync(till, e => Z(e)["cash"]!["drops"] = 1));
        Assert.Equal("SHIFT_MISMATCH", await SendAsync(till, e => Z(e)["variances"]![1]!["variance"] = 5));
        Assert.Equal("SHIFT_MISMATCH", await SendAsync(till, e => Z(e)["cash"]!["float"] = Money.Max));
        // Nobody approved it, or somebody did who may not.
        Assert.Equal("APPROVAL_REQUIRED", await SendAsync(till, e => Z(e)["threshold"] = 0));
        Assert.Equal("INVALID_SESSION", await SendAsync(till, e => Z(e)["approverId"] = cashier.UserId.ToString()));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM shift"));

        Assert.Equal("accepted", await SendAsync(till, _ => { }));
        Assert.Equal("INVALID_SESSION", await SendAsync(till, _ => { }, "not the proof"));
        Assert.Equal("CONFLICT", await SendAsync(till, e => Z(e)["registerName"] = "Another"));
        await till.Till.SyncOnceAsync();
        Assert.Equal("sent", Assert.Single(await till.Till.Shifts.ClosedAsync(cashier)).Status);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM shift"));

        async Task<string> SendAsync(TestTill from, Action<JsonNode> forge, string? proof = null)
        {
            var body = JsonSerializer.SerializeToNode(
                ShiftClosedEvent.Of(till.Till.Register.OrgId, cashier.Session.Id, report),
                DomainJson.Default.ShiftClosedEvent
            )!;
            forge(body);
            var upload = new ShiftUpload(Guid.CreateVersion7(), proof ?? cashier.Session.Token, body.Deserialize<JsonElement>());
            return (await from.Till.Client.SendShiftAsync(upload)).Rejected?.Code ?? "accepted";
        }

        static JsonNode Z(JsonNode made) => made["shift"]!["report"]!;
    }

    [Fact]
    public async Task A_cashier_who_lost_the_right_is_refused_and_the_z_stays_on_the_till()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var (cashier, report) = await CloseAsync(till, await till.ReadyAsync());
        await database.RevokeAsync("shift.write");
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 1), (till.Till.Status.Pending, till.Till.Status.Blocked));
        var refused = Assert.Single(await till.Till.Shifts.ClosedAsync(cashier));
        Assert.Equal(("rejected", report.ShiftId), (refused.Status, refused.Report.ShiftId));
        Assert.NotEmpty(refused.Reason!);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM shift"));
    }

    [Fact]
    public async Task A_box_put_back_from_before_the_close_is_sent_the_z_again()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var cashier = await till.ReadyAsync();
        await box.KillAsync();
        await database.BackUpAsync();
        await box.StartAsync();
        var (_, report) = await CloseAsync(till, cashier);
        await till.Till.SyncOnceAsync();
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM shift"));
        await box.KillAsync();
        await database.RestoreAsync();
        await box.StartAsync();
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal(report.ShiftId.ToString(), await database.OneAsync("SELECT id FROM shift"));
        Assert.Equal("sent", Assert.Single(await till.Till.Shifts.ClosedAsync(cashier)).Status);
    }

    /// <summary>One cedi short, which nobody has to approve.</summary>
    private static async Task<(Cashier Cashier, ZReport Report)> CloseAsync(TestTill till, Cashier cashier)
    {
        var count = NativeShiftCloseTests.Count((1_000_000, 1), (500_000, 1), (200_000, 2), (50_000, 1), (20_000, 2));
        await till.Till.Shifts.CountAsync(cashier, count);
        return (cashier, await till.Till.Shifts.CloseAsync(cashier));
    }
}
