using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>A wallet return queued offline is paid once, or held for review if the till loses the reply.</summary>
public sealed class WalletQueueTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restart_knows_whether_the_till_started_sending_the_queued_payout(bool interrupt)
    {
        using var provider = new FakePaystack();
        provider.Say("/charge", "success");
        provider.Say("/refund", "processed");
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database, provider.Address);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var cashier = await till.ReadyAsync();
        var basket = await till.Counter.ScanAsync(cashier, WebCounter.Milo);
        await till.Counter.AskMomoAsync(cashier, basket, 689_000, "0241234567", "mtn");
        await Until.TrueAsync(async () => await database.OneAsync("SELECT status FROM payment") == "confirmed");
        await till.Till.SyncOnceAsync();
        var receipt = (await till.Counter.PayAsync(cashier, await till.Counter.ReadAsync(cashier), null)).Receipt!;
        await till.Till.SyncOnceAsync();
        var found = await till.Till.Returns.OpenAsync(receipt.SaleId);
        await box.KillAsync();
        var line = new ReturnedLine(found.Sold.Sale.Lines.Single().Id, 1_000);
        await till.Till.Returns.RefundAsync(cashier, found, new(Guid.CreateVersion7(), [line], TenderKinds.Momo, "Dented"));
        await box.StartAsync();
        if (interrupt)
        {
            // Stop the client while the box handles the original request, before the till records a failed attempt.
            await using var hold = await database.Source.OpenConnectionAsync();
            await using var transaction = await hold.BeginTransactionAsync();
            await using var command = hold.CreateCommand();
            command.CommandText = "LOCK TABLE refund IN ACCESS EXCLUSIVE MODE";
            await command.ExecuteNonQueryAsync();
            using var cut = new CancellationTokenSource();
            var sending = till.Till.SyncOnceAsync(cut.Token);
            await Until.TrueAsync(async () =>
                await database.OneAsync(
                    "SELECT count(*) FROM pg_locks WHERE relation='refund'::regclass AND NOT granted AND database=(SELECT oid FROM pg_database WHERE datname=current_database())"
                ) != "0"
            );
            await cut.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
            await box.KillAsync();
            await transaction.RollbackAsync();
            await box.StartAsync();
        }
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        await Until.TrueAsync(async () =>
            await database.OneAsync("SELECT count(*) FROM payment_refund WHERE status <> 'pending'") == "1"
        );
        Assert.Equal(interrupt ? "manual" : "processed", await database.OneAsync("SELECT status FROM payment_refund"));
        // Only the reply was lost here. No box was restored, so the reason must not say so.
        Assert.Equal(
            interrupt ? "This refund may already have been sent. Check the payment provider first." : "",
            await database.OneAsync("SELECT coalesce(failure_reason, '') FROM payment_refund")
        );
        Assert.Equal(interrupt ? 0 : 1, provider.Asked.Count(a => a.Path == "/refund"));
    }
}
