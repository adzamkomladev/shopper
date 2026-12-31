using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Sync;

namespace Shopper.Desktop.Sync;

/// <summary>One full pass between the till and the server: greet, send everything waiting, then read every change.</summary>
internal sealed class Exchange(
    RegisterFile register,
    ShopClient client,
    LocalStore store,
    LocalCommands commands,
    LocalCatalogue catalogue,
    Approvals approvals,
    TillClock clock,
    string version,
    Relocation relocation
)
{
    private readonly Outbox _outbox = new(register, store, commands);
    private readonly ReceiptUploads _receipts = new(register, client, store, commands);
    private readonly DocumentUploads _documents = new(register, client, store, commands);
    private readonly Downloads _downloads = new(register, store, commands, catalogue);
    private readonly MomoAnswers _momo = new(register, client, store, commands);
    private static readonly TimeSpan ApproversAge = TimeSpan.FromMinutes(15);
    private DateTimeOffset _approversAt;
    private volatile bool _greeted;

    /// <summary>Grows when a payment or a document moved, which none of the counts may show.</summary>
    public int News { get; private set; }

    public async Task RunAsync(Func<Task> progress, CancellationToken ct)
    {
        if (!_greeted)
            await GreetAsync(ct);
        await SendAsync(progress, ct);
        if (await _documents.RunAsync(ct) | await _momo.RefreshAsync(ct))
            News++;
        await progress();
        while (await ReceiveAsync(ct)) { }
        await _receipts.RunAsync(ct);
        if (DateTimeOffset.UtcNow - _approversAt < ApproversAge)
            return;
        await approvals.ReplaceAsync(await client.ApproversAsync(ct));
        _approversAt = DateTimeOffset.UtcNow;
    }

    /// <summary>The next pass introduces the till again: the server may have been replaced or restored.</summary>
    public void Forget() => (_greeted, _approversAt) = (false, default);

    public async Task<(int Pending, int Blocked, string? Cursor)> StandingAsync()
    {
        var (sales, stopped) = await _outbox.CountAsync();
        var (documents, refused) = await _documents.CountAsync();
        var at = await _downloads.PositionAsync();
        return (sales + documents, stopped + refused, at.Started ? at.Cursor : null);
    }

    private async Task GreetAsync(CancellationToken ct)
    {
        var used = await store.ReadAsync(db => ReceiptNumbers.LastUsed(db, register));
        var sent = DateTimeOffset.UtcNow;
        var answer = await client.HandshakeAsync(
            new(Guid.CreateVersion7(), version, Protocol.Version, used),
            ct,
            relocation.FollowAsync
        );
        // The server read its clock somewhere in the round trip; the middle keeps the network's delay out of it.
        var middle = sent + (DateTimeOffset.UtcNow - sent) / 2;
        var offset = (long)(middle - answer.ServerTime).TotalMilliseconds;
        await commands.RunAsync("till.receipts.sync", new LocalActor(), db =>
        {
            ReceiptNumbers.Keep(db, register, answer.Receipts);
            db.Execute(
                $"""
                UPDATE till_state SET clock_offset_ms = {offset}
                WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
                """
            );
            return (0, new LocalAudit(new JsonObject { ["clockOffsetMs"] = offset, ["held"] = answer.Held }));
        });
        clock.Measured(offset);
        await _outbox.ReplayAsync(answer);
        _greeted = true;
    }

    private async Task SendAsync(Func<Task> progress, CancellationToken ct)
    {
        while (await _outbox.NextAsync() is { } batch)
        {
            await _outbox.SettleAsync(await PushAsync(batch, ct));
            await progress();
        }
    }

    /// <summary>A batch the server cannot read is sent one sale at a time, so one bad sale cannot hold up the rest.</summary>
    private async Task<PushResponse> PushAsync(PushRequest batch, CancellationToken ct)
    {
        try
        {
            return await client.PushAsync(batch, ct);
        }
        catch (ServerRefused unreadable) when (unreadable.Status is 400 or 413 or 422)
        {
            var single = batch.Events.Count == 1 ? batch : (await _outbox.NextAsync(1))!;
            if (batch.Events.Count > 1)
                return await PushAsync(single, ct);
            var id = single.Events[0].GetProperty("sale").GetProperty("localId").GetGuid();
            var rejected = new RejectedSale(id, unreadable.Code ?? "MALFORMED", unreadable.Message);
            var answer = await client.HandshakeAsync(new(batch.RequestId, version, Protocol.Version, batch.ReceiptLastUsed), ct);
            return new PushResponse(batch.RequestId, [], [rejected], answer.Receipts);
        }
    }

    /// <returns>Whether there is more to read.</returns>
    private async Task<bool> ReceiveAsync(CancellationToken ct)
    {
        var at = await _downloads.PositionAsync();
        var page = await client.ChangesAsync(at.Cursor, at.Started, ct);
        if (page.Changes?.Any(c => c.V > Downloads.Version) == true)
            throw new ServerRefused(409, "PROTOCOL", "The server is newer than this till. Update this till.");
        if (page.Snapshot || page.Changes!.Any(c => c.V < Downloads.Version))
        {
            var snapshot = await client.SnapshotAsync(ct);
            if (snapshot.V != Downloads.Version)
                throw new ServerRefused(
                    409,
                    "PROTOCOL",
                    "This till and the server are different versions. Update the older one."
                );
            // Asked after the snapshot was taken: whatever is signed later is past its cursor and comes by the feed.
            await _downloads.ReplaceAsync(snapshot, await FiscalCopy.SkippedAsync(register, store, client, ct));
            return true;
        }
        if (page.Changes!.Count > 0 || page.Cursor != at.Cursor)
            await _downloads.ApplyAsync(page);
        return page.HasMore;
    }
}
