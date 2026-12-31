using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class LateNudgeTests
{
    [Fact]
    public async Task A_completed_screen_action_can_nudge_after_the_till_has_closed()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        await till.Till.SyncOnceAsync();
        var allowCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingScreenAction = Task.Run(async () =>
        {
            await allowCompletion.Task;
            till.Till.Nudge();
        });
        await till.LeaveAsync();
        allowCompletion.SetResult();
        await pendingScreenAction;
        var reopened = await TestTill.OpenAsync(till.Folder);
        await reopened.Till.SyncOnceAsync();
        Assert.True(reopened.Till.Status.Ready);
        await reopened.LeaveAsync();
    }
}
