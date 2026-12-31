using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>T04: a till that ran v1 yesterday opens v2 as the same till, and a takeover that fails costs nothing.</summary>
public sealed class OlderTillTests
{
    private static readonly Uri Nowhere = new("http://127.0.0.1:9");

    [Fact]
    public async Task The_same_register_carries_on_with_everything_it_held()
    {
        using var older = new OlderProfile(Nowhere);
        var folder = TestTill.NewFolder();
        var before = OlderProfile.Everything(older.Database);

        using (var home = RegisterHome.Take(folder)!)
        {
            Assert.True(OlderTill.MoveIn(home, older.Folder));
            // v1 can no longer start as this register, and a second run has nothing left to do.
            Assert.False(File.Exists(Path.Combine(older.Folder, "register.json")));
            Assert.False(OlderTill.MoveIn(home, older.Folder));
        }

        await using var till = await TestTill.OpenAsync(folder);
        Assert.Equal(Golden.Id("deviceId"), till.Till.Register.DeviceId);
        Assert.Equal("Front till", till.Till.Register.RegisterName);
        var after = await till.Till.Store.ReadAsync(OlderProfile.Everything);
        Assert.Empty(before.Keys.Except(after.Keys));
        // A later step may add a column at the end. Whatever v1 wrote is still there, unchanged.
        foreach (var (table, rows) in before)
        {
            Assert.Equal(rows.Count, after[table].Count);
            Assert.All(rows.Zip(after[table]), row => Assert.StartsWith(row.First, row.Second, StringComparison.Ordinal));
        }
        // A MoMo payment v1 already used for a sale cannot pay for another.
        Assert.Equal(
            await till.OneAsync("SELECT count(*) FROM payment_intent WHERE status = 'confirmed'"),
            await till.OneAsync("SELECT count(*) FROM payment_intent p JOIN local_sale l ON l.id = p.sale_id")
        );

        // Spelled out, because these are what a shop would lose.
        Assert.Equal(
            "BR01|T01|20|20|20",
            await till.OneAsync(
                "SELECT branch_code, device_code, receipt_last_used, last_outbox_seq, pull_cursor FROM till_state"
            )
        );
        Assert.Equal(
            ["held|Auntie Esi", "open|", "voided|"],
            await till.RowsAsync("SELECT status, name FROM sale_draft ORDER BY status")
        );
        Assert.Equal("open", await till.OneAsync("SELECT status FROM shift"));
        Assert.Equal("1", await till.OneAsync("SELECT count(*) FROM outbox"));
        var chain = await till.Till.Store.ReadAsync(Verify);
        Assert.Equal(
            (Golden.Data["till"]!["auditCount"]!.GetValue<int>(), Golden.Data["till"]!["auditHead"]!.GetValue<string>()),
            chain
        );
    }

    [Fact]
    public void A_takeover_stopped_halfway_finishes_the_next_time()
    {
        using var older = new OlderProfile(Nowhere);
        var register = Path.Combine(older.Folder, "register.json");
        var file = File.ReadAllBytes(register);
        using var home = RegisterHome.Take(TestTill.NewFolder())!;
        OlderTill.MoveIn(home, older.Folder);
        var taken = File.ReadAllBytes(home.Database);

        // As if the power went before v1's file was set aside.
        File.WriteAllBytes(register, file);
        Assert.True(OlderTill.MoveIn(home, older.Folder));

        Assert.False(File.Exists(register));
        Assert.Equal(taken, File.ReadAllBytes(home.Database));
    }

    [Fact]
    public void A_takeover_that_fails_leaves_v1_usable_and_nothing_half_made()
    {
        using var older = new OlderProfile(Nowhere);
        using var home = RegisterHome.Take(TestTill.NewFolder())!;

        older.Seal(new string('0', 64));
        var untouched = older.Fingerprint();
        Assert.Throws<LocalStoreException>(() => OlderTill.MoveIn(home, older.Folder));
        Assert.Equal(untouched, older.Fingerprint());
        Assert.Null(home.Read());
        Assert.False(File.Exists(home.Database));

        // Damage in the data itself is found before the till changes hands.
        older.Seal(OlderProfile.Key);
        var data = File.ReadAllBytes(older.Database);
        File.WriteAllBytes(older.Database, data[..(data.Length / 2)]);
        Assert.Throws<LocalStoreException>(() => OlderTill.MoveIn(home, older.Folder));
        Assert.Null(home.Read());

        File.WriteAllBytes(older.Database, data);
        Assert.True(OlderTill.MoveIn(home, older.Folder));
    }

    [Fact]
    public void A_new_till_and_an_upgraded_one_have_the_same_schema()
    {
        const string schema = "SELECT type, name, coalesce(sql, '') FROM sqlite_master ORDER BY type, name";
        var folder = TestTill.NewFolder();
        using (LocalStore.Open(Path.Combine(folder, "new.sqlite"), OlderProfile.Key)) { }
        using var made = LocalStore.Connect(Path.Combine(folder, "new.sqlite"), OlderProfile.Key);
        using var older = new OlderProfile(Nowhere);
        using var left = LocalStore.Connect(older.Database, OlderProfile.Key);
        Assert.Equal(["15"], TestTill.Rows(left, "PRAGMA user_version"));
        LocalSchema.Apply(left);

        Assert.Equal(TestTill.Rows(left, schema), TestTill.Rows(made, schema));
        Assert.Equal(TestTill.Rows(left, "PRAGMA user_version"), TestTill.Rows(made, "PRAGMA user_version"));
    }

    /// <summary>Recomputes the till's audit chain.</summary>
    internal static (int Count, string Head) Verify(SqliteConnection db)
    {
        var entries = db.Query(
            $"""
            SELECT id, org_id, actor_id, role, device_id, branch_id, approver_id, reason, entity, entity_id, before, after,
              app_version, command, payload, chain_seq, prev_hash, created_at, device_time, hash FROM till_audit ORDER BY chain_seq
            """,
            r =>
                (
                    Entry: new AuditEntry
                    {
                        Id = r.Id(0),
                        OrgId = r.Id(1),
                        ActorId = r.MaybeId(2),
                        Role = r.Text(3),
                        DeviceId = r.MaybeId(4),
                        BranchId = r.MaybeId(5),
                        ApproverId = r.MaybeId(6),
                        Reason = r.Text(7),
                        Entity = r.Text(8),
                        EntityId = r.MaybeId(9),
                        Before = JsonNode.Parse(r.Text(10) ?? "null"),
                        After = JsonNode.Parse(r.Text(11) ?? "null"),
                        AppVersion = r.GetString(12),
                        Command = r.GetString(13),
                        Payload = JsonNode.Parse(r.GetString(14))!,
                        ChainSeq = r.GetInt64(15),
                        PrevHash = r.GetString(16),
                        CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(17)),
                        DeviceTime = r.Long(18) is { } at ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null,
                    },
                    Hash: r.GetString(19)
                )
        );
        var previous = AuditEntry.Genesis;
        foreach (var (entry, hash) in entries)
        {
            Assert.Equal((previous, hash), (entry.PrevHash, entry.Hash()));
            previous = hash;
        }
        return (entries.Count, previous);
    }
}
