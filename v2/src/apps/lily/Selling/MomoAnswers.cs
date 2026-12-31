using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Sync;

namespace Shopper.Desktop.Selling;

/// <summary>
/// Asks the server what became of every MoMo payment still open. It runs with each sync, which the server's live signal
/// starts the moment a payer answers, so a payment is settled even after this till was closed or lost its connection.
/// </summary>
internal sealed class MomoAnswers(RegisterFile register, ShopClient client, LocalStore store, LocalCommands commands)
{
    /// <summary>Longer than a request may take, so one still on its way is not called lost.</summary>
    private static readonly TimeSpan Lost = TimeSpan.FromMinutes(1);

    /// <summary>How long money that comes in after all is still looked for.</summary>
    private static readonly TimeSpan Late = TimeSpan.FromDays(2);

    /// <returns>Whether any payment moved.</returns>
    public async Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        var moved = false;
        foreach (var open in await store.ReadAsync(db => MomoRows.Unanswered(db, register)))
        {
            try
            {
                moved |= await KeepAsync(await client.MomoAsync(open.Reference, open.Proof, ct));
            }
            catch (ServerRefused missing) when (missing.Status == 404 && DateTimeOffset.UtcNow - open.At > Lost)
            {
                moved |= await NeverSentAsync(open.Reference);
            }
            // Someone else's sign-in, or one that ended: the next time that cashier signs in it is asked again.
            catch (ServerRefused) { }
            catch (ServerUnreachable)
            {
                return moved;
            }
        }
        return moved | await LateAsync(ct);
    }

    private async Task<bool> LateAsync(CancellationToken ct)
    {
        var moved = false;
        foreach (var proof in await store.ReadAsync(db => MomoRows.Ended(db, register, DateTimeOffset.UtcNow - Late)))
            try
            {
                foreach (var view in await client.UnusedMomoAsync(proof, ct))
                    if (view.Status == MomoStatus.Confirmed)
                        moved |= await KeepAsync(view);
            }
            catch (Exception missed) when (missed is ServerRefused or ServerUnreachable) { }
        return moved;
    }

    public async Task<bool> KeepAsync(MomoView view)
    {
        var known = await store.ReadAsync(db => MomoRows.One(db, register.OrgId, view.Reference));
        if (known is null || known.Status == view.Status)
            return false;
        return await commands.RunAsync("till.payment.updated", new LocalActor(), db =>
        {
            var moved = MomoRows.Update(db, register.OrgId, view, DateTimeOffset.UtcNow);
            var audit = new JsonObject { ["reference"] = view.Reference, ["status"] = view.Status };
            return (moved, new LocalAudit(audit, "payment"));
        });
    }

    private async Task<bool> NeverSentAsync(string reference)
    {
        var known = await store.ReadAsync(db => MomoRows.One(db, register.OrgId, reference));
        return known is not null
            && await KeepAsync(
                known with
                {
                    Status = MomoStatus.Failed,
                    FailureReason = "The shop's server never got this request.",
                }
            );
    }
}
