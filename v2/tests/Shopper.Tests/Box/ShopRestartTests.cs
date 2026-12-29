using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.SignalR.Client;
using Shopper.Contracts;
using Shopper.Desktop.Sync;
using Shopper.Domain;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>T22. Lose the reply between the server and the browser. The rest of the shop stays put.</summary>
public sealed class ShopRestartTests
{
    [Fact]
    public Task Power_cut_with_a_sale_in_flight() => RecoverAsync(false);

    [Fact]
    public Task Update_and_rollback_preserve_the_same_sale_and_running_timer()
    {
        Assert.SkipUnless(
            OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("SHOPPER_PREVIOUS_BOX") is not null,
            "Set SHOPPER_PREVIOUS_BOX to the previous Linux release to exercise replacement and rollback."
        );
        return RecoverAsync(true);
    }

    private static async Task RecoverAsync(bool update)
    {
        await using var db = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(db);
        var yaw = await register.SignInAsync(shop, db, "Yaw Boateng", "1357");
        var previous = update ? Environment.GetEnvironmentVariable("SHOPPER_PREVIOUS_BOX") : null;
        await using var box = await Box.StartAsync(db);
        if (update)
        {
            await StopAsync(box);
            await box.StartAsync(previous);
        }
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var cashier = await till.ReadyAsync();
        till.Till.Connect();
        using var browser = new Browser(box.Address, new CutReply(box, update));
        await browser.RegisterAsync(db, "Front");
        var basket = await browser.ScanAsync();
        var (hub, heard) = await box.ListenAsync(register);
        await using var _ = hub;
        var product = await db.OneAsync("SELECT id FROM product WHERE sku='MILO-400'");
        var due = IsoTime.Truncate(DateTimeOffset.UtcNow.AddSeconds(5));
        var later = new SetPriceRequest(710_000, "Delivery", ValidFrom: due);
        var answer = await box.SendAsync(HttpMethod.Post, $"/api/prices/{product}", later, register, yaw.Token);
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync());
        await Until.TrueAsync(async () =>
            await db.OneAsync(
                "SELECT count(*) FROM workflow_run WHERE type='price.window' AND status='waiting' AND current_step='schedule'"
            ) == "1"
        );
        await Assert.ThrowsAsync<HttpRequestException>(() => browser.ChargeAsync(basket));
        Assert.True(box.Process.HasExited);
        var number = await db.OneAsync($"SELECT receipt_number FROM sale WHERE id='{basket}'");
        await Until.TrueAsync(
            () => Task.FromResult(till.Till.Status.Server == ServerState.Offline),
            () => $"After the stop, the till still reports {till.Till.Status.Server}. {box.Log}"
        );
        var other = (await till.SellAsync(cashier, WebCounter.Milo, 700_000)).Receipt!;
        Assert.NotEqual(number, other.Header.ReceiptNumber);
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM sale"));
        await box.StartAsync();
        Assert.Equal(HttpStatusCode.Redirect, await browser.StatusAsync($"/checkout/charges/{basket}"));
        Assert.Contains(number, await browser.ChargeAsync(basket));
        await Until.TrueAsync(() => Task.FromResult(hub.State == HubConnectionState.Connected), () => box.Log, 60);
        await Until.TrueAsync(async () => await db.OneAsync("SELECT count(*) FROM sale") == "2", () => box.Log, 45);
        await till.Counter.ScanAsync(cashier, WebCounter.Milo);
        await Until.TrueAsync(
            async () =>
                await db.OneAsync(
                    "SELECT count(*) FROM workflow_run WHERE type='price.window' AND status='completed' AND current_step='start'"
                ) == "1",
            () => box.Log,
            55
        );
        await Until.TrueAsync(
            async () => (await till.Counter.ReadAsync(cashier)).Quote.Lines.Single().Line!.Tax.UnitPrice == 710_000,
            () => box.Log,
            55
        );
        Assert.True(DateTimeOffset.UtcNow >= due);
        Assert.Equal(
            "1",
            await db.OneAsync("SELECT count(*) FROM audit_log WHERE command='price.publish' AND payload->>'phase'='start'")
        );
        var next = new SetPriceRequest(720_000, "Second delivery");
        await box.SendAsync(HttpMethod.Post, $"/api/prices/{product}", next, register, yaw.Token);
        await Until.TrueAsync(() => Task.FromResult(heard.Any(m => m.Topic == "catalogue")), () => box.Log);
        await Until.TrueAsync(async () =>
            (await till.Counter.ReadAsync(cashier)).Quote.Lines.Single().Line!.Tax.UnitPrice == 720_000
        );
        if (update)
        {
            var shutdown = Stopwatch.StartNew();
            await StopAsync(box);
            Assert.True(shutdown.Elapsed < TimeSpan.FromSeconds(15), $"Live clients delayed shutdown by {shutdown.Elapsed}.");
            Assert.NotNull(
                (await till.Counter.PayAsync(cashier, await till.Counter.ReadAsync(cashier), TestTill.Cash(800_000))).Receipt
            );
            await box.StartAsync(previous);
            Assert.Contains(number, await browser.ChargeAsync(basket));
            await Until.TrueAsync(async () => await db.OneAsync("SELECT count(*) FROM sale") == "3", () => box.Log, 60);
            await StopAsync(box);
            await box.StartAsync();
            Assert.Contains(number, await browser.ChargeAsync(basket));
        }
        var expected = update ? "3" : "2";
        Assert.Equal(expected, await db.OneAsync("SELECT count(DISTINCT receipt_number) FROM sale"));
        Assert.Equal(expected, await db.OneAsync("SELECT count(*) FROM journal_entry WHERE source='sale'"));
        Assert.Equal(expected, await db.OneAsync("SELECT count(*) FROM stock_movement WHERE reason='sale'"));
        Assert.Empty(await db.RowsAsync("SELECT entry_id FROM journal_line GROUP BY entry_id HAVING sum(amount)<>0"));
    }

    private sealed class CutReply(Box box, bool update) : DelegatingHandler
    {
        private bool _cut;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (_cut || request.RequestUri!.AbsolutePath != "/checkout/charge")
                return response;
            _cut = true;
            Assert.StartsWith("/sales/", response.Headers.Location!.OriginalString);
            response.Dispose();
            if (update)
                await StopAsync(box);
            else
                await box.KillAsync();
            throw new HttpRequestException("The charge reply was lost.");
        }
    }

    private static async Task StopAsync(Box box)
    {
        using var signal = Process.Start("kill", ["-TERM", box.Process.Id.ToString()])!;
        await signal.WaitForExitAsync();
        Assert.Equal(0, signal.ExitCode);
        await box.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(40));
        Assert.True(box.Process.ExitCode == 0, $"Box exited with {box.Process.ExitCode}.\n{box.Log}");
    }
}
