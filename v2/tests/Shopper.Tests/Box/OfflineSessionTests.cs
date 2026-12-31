using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>T06: the running box takes what a v1 till did in an offline session, if it follows from a live server session.</summary>
public sealed class OfflineSessionTests
{
    private const string Adopted = "SELECT count(*) FROM cashier_session WHERE parent_session_id IS NOT NULL";

    [Fact]
    public async Task A_v1_sale_from_an_offline_session_is_taken_and_the_session_recorded_once()
    {
        var (database, box) = await OfflineRegister.StartAsync();
        await using var _ = database;
        await using var __ = box;
        var till = new OfflineRegister(box);
        var id = Guid.CreateVersion7();

        Assert.Equal("accepted", await till.PushAsync(id));
        Assert.Equal("accepted", await till.PushAsync(id));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM sale"));
        Assert.Equal("1", await database.OneAsync(Adopted));
        Assert.Equal(
            "1",
            await database.OneAsync(
                $"SELECT count(*) FROM audit_log WHERE command = 'cashier.session.offline' AND entity_id = '{id}' AND actor_id IS NOT NULL"
            )
        );
        var other = await till.PostAsync("/api/sync/sessions", Upload(Guid.CreateVersion7()));
        Assert.True(other["adopted"]!.GetValue<bool>());
        // The id is taken: another proof cannot stand in for it.
        var forged = Upload(id);
        forged["proof"] = $"{new string('0', 64)}.{id}";
        Assert.False((await till.PostAsync("/api/sync/sessions", forged))["adopted"]!.GetValue<bool>());
        // A discount waits for the server, whatever the cashier's role holds.
        Assert.Equal("INVALID_SESSION", await till.PushAsync(id, sale: "line discount"));
        // Adopted, but it had run out by the time of the sale.
        var over = OfflineRegister.Session(OfflineRegister.Noon.AddHours(-8));
        Assert.Equal("INVALID_SESSION", await till.PushAsync(Guid.CreateVersion7(), over));
    }

    [Fact]
    public async Task A_session_that_does_not_follow_from_a_live_server_session_is_refused()
    {
        var (database, box) = await OfflineRegister.StartAsync();
        await using var _ = database;
        await using var __ = box;
        var till = new OfflineRegister(box);
        var id = Guid.CreateVersion7();
        var noon = OfflineRegister.Noon;
        // The role holds it, and the parent session never did.
        var later = OfflineRegister.Kept[^1];
        await database.RunAsync($"UPDATE cashier_session SET permissions = permissions - '{later}'");
        var parents = OfflineRegister.Kept[..^1];
        JsonObject Session(DateTimeOffset? at = null, TimeSpan? length = null, string[]? permissions = null) =>
            OfflineRegister.Session(at, length, permissions ?? parents);

        (string Why, string? Proof, JsonObject Session)[] refusals =
        [
            ("another proof", $"{new string('0', 64)}.{id}", Session()),
            ("no session id", Golden.Proof, Session()),
            ("before the parent", null, Session(noon.AddHours(-13))),
            ("after seven days", null, Session(noon.AddDays(7))),
            ("over eight hours", null, Session(length: TimeSpan.FromSeconds(8 * 3600 + 1))),
            ("no time at all", null, Session(length: TimeSpan.Zero)),
            ("more than the parent", null, Session(permissions: [.. parents, later])),
            ("a manager's power", null, Session(permissions: [.. parents, "refund.approve"])),
        ];
        foreach (var (why, proof, session) in refusals)
        {
            Assert.True(await till.PushAsync(id, session, proof) == "INVALID_SESSION", why);
            Assert.True(await database.OneAsync(Adopted) == "0", why);
        }

        await database.RunAsync(
            """
            INSERT INTO branch (org_id, store_id, name, code) SELECT org_id, store_id, 'Kaneshie', 'BR77' FROM branch LIMIT 1;
            INSERT INTO device (org_id, branch_id, name) SELECT org_id, branch_id, 'Another till' FROM device LIMIT 1;
            """
        );
        (string Change, string Back)[] changes =
        [
            ("revoked_at = now()", "revoked_at = NULL"),
            ("device_id = (SELECT id FROM device WHERE name = 'Another till')", $"device_id = '{Golden.Id("deviceId")}'"),
            ("branch_id = (SELECT id FROM branch WHERE name = 'Kaneshie')", $"branch_id = '{Golden.Id("branchId")}'"),
        ];
        foreach (var (change, back) in changes)
        {
            await database.RunAsync($"UPDATE cashier_session SET {change}");
            Assert.True(await till.PushAsync(id, Session()) == "INVALID_SESSION", change);
            Assert.True(await database.OneAsync(Adopted) == "0", change);
            await database.RunAsync($"UPDATE cashier_session SET {back}");
        }
        await database.RevokeAsync("sale.create");
        Assert.Equal("INVALID_SESSION", await till.PushAsync(id, Session()));
        Assert.Equal(("0", "0"), (await database.OneAsync(Adopted), await database.OneAsync("SELECT count(*) FROM sale")));
        // Nothing else stood in the way.
        await database.GrantAsync("sale.create");
        Assert.Equal("accepted", await till.PushAsync(id, Session()));
    }

    [Theory]
    [InlineData("UPDATE member SET deactivated_at = '2026-10-15T11:30:00Z'")]
    [InlineData(
        """
        INSERT INTO branch (org_id, store_id, name, code) SELECT org_id, store_id, 'Kaneshie', 'BR77' FROM branch LIMIT 1;
        INSERT INTO member_branch (org_id, member_id, branch_id, created_at)
        SELECT m.org_id, m.id, b.id, '2026-10-15T11:30:00Z' FROM member m JOIN branch b ON b.org_id = m.org_id AND b.name = 'Kaneshie'
        """
    )]
    public async Task Someone_who_left_is_cut_off_at_that_moment_and_what_they_sold_before_stands(string leave)
    {
        var (database, box) = await OfflineRegister.StartAsync();
        await using var _ = database;
        await using var __ = box;
        var till = new OfflineRegister(box);
        await database.RunAsync(leave);
        Assert.Equal("INVALID_SESSION", await till.PushAsync(Guid.CreateVersion7()));
        Assert.Equal(
            "11:30",
            await database.OneAsync(
                "SELECT to_char(expires_at AT TIME ZONE 'UTC', 'HH24:MI') FROM cashier_session WHERE parent_session_id IS NOT NULL"
            )
        );
        await database.RunAsync(
            """
            UPDATE member SET deactivated_at = '2026-10-15T12:30:00Z' WHERE deactivated_at IS NOT NULL;
            UPDATE member_branch SET created_at = '2026-10-15T12:30:00Z';
            """
        );
        Assert.Equal("accepted", await till.PushAsync(Guid.CreateVersion7()));
    }

    [Theory]
    [InlineData("UPDATE member SET deactivated_at = '2026-10-15T11:30:00Z'")]
    [InlineData(
        """
        INSERT INTO branch (org_id, store_id, name, code) SELECT org_id, store_id, 'Kaneshie', 'BR77' FROM branch LIMIT 1;
        INSERT INTO member_branch (org_id, member_id, branch_id, created_at)
        SELECT m.org_id, m.id, b.id, '2026-10-15T11:30:00Z' FROM member m JOIN branch b ON b.org_id = m.org_id AND b.name = 'Kaneshie'
        """
    )]
    public async Task Leaving_the_branch_also_limits_a_session_already_adopted(string leave)
    {
        var (database, box) = await OfflineRegister.StartAsync();
        await using var _ = database;
        await using var __ = box;
        var till = new OfflineRegister(box);
        var id = Guid.CreateVersion7();
        Assert.True((await till.PostAsync("/api/sync/sessions", Upload(id)))["adopted"]!.GetValue<bool>());
        await database.RunAsync(leave);
        Assert.Equal("INVALID_SESSION", await till.PushAsync(id));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM sale"));
    }

    /// <summary>Whichever request reaches the box first brings the session with it.</summary>
    [Fact]
    public async Task Every_upload_can_be_the_first_the_box_hears_of_the_session()
    {
        var (database, box) = await OfflineRegister.StartAsync();
        await using var _ = database;
        await using var __ = box;
        var till = new OfflineRegister(box);
        var (org, some, noon) = (Shop.Register.OrgId, Guid.CreateVersion7(), OfflineRegister.Noon);
        var nothing = JsonSerializer.SerializeToElement(new Dictionary<string, string>());
        (string Path, Func<Guid, string, object> Body)[] requests =
        [
            ("stock", (_, proof) => new StockUpload(some, proof, nothing)),
            ("refunds", (_, proof) => new RefundUpload(some, proof, nothing)),
            ("customers", (id, proof) =>
                new CustomerUpload(some, proof, new(1, CustomerEvent.Updated, new(org, id, noon, some)))
            ),
            ("accounts/payments", (id, proof) =>
                new AccountPaymentUpload(
                    some,
                    proof,
                    new(1, AccountPaymentEvent.Recorded, new(org, id, noon, some, some, some, "cash", 10_000, null))
                )
            ),
            ("customers/holds", (id, proof) => new HoldRequest(some, proof, new(some, org, id, some, "credit", 10_000))),
            ($"customers/holds/{some}/release", (id, proof) => new ReleaseRequest(some, proof, new(org, id))),
            ($"customers/{some}/account", (id, proof) => new AccountRequest(proof, new(org, id))),
        ];
        foreach (var (path, body) in requests)
        {
            var id = Guid.CreateVersion7();
            var answer = await till.SendAsync($"/api/sync/{path}", body(id, OfflineRegister.ProofOf(id)));
            var known = await database.OneAsync($"SELECT count(*) FROM cashier_session WHERE id = '{id}'");
            Assert.True(known == "1", $"{path}: {answer.ToJsonString()}");
        }
    }

    private static JsonObject Upload(Guid id) =>
        new() { ["proof"] = OfflineRegister.ProofOf(id), ["offline"] = OfflineRegister.Session() };
}
