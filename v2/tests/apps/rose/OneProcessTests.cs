using Microsoft.AspNetCore.SignalR.Client;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>T21: pages, API, live updates, jobs and workflows all come from one Shopper process.</summary>
public sealed class OneProcessTests
{
    [Fact]
    public async Task One_process_serves_the_shop_and_a_waiting_workflow_survives_power_loss()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var yaw = await register.SignInAsync(shop, database, "Yaw Boateng", "1357");
        var product = await database.OneAsync("SELECT id FROM product WHERE sku = 'MILO-400'");
        await using var box = await Box.StartAsync(database);

        // The page and the API answer on the same port.
        Assert.Contains("data-page", await box.Http.GetStringAsync("/sign-in"));
        Assert.Contains("Makola Fresh Market", await box.Http.GetStringAsync("/api/shop"));

        // A committed change reaches a listening till: command, staged job, worker, hub.
        var (hub, heard) = await box.ListenAsync(register);
        await using var _ = hub;
        var now = await box.SendAsync(
            HttpMethod.Post,
            $"/api/prices/{product}",
            new SetPriceRequest(700_000, "New delivery"),
            register,
            yaw.Token
        );
        Assert.True(now.IsSuccessStatusCode, await now.Content.ReadAsStringAsync());
        await Until.TrueAsync(() => Task.FromResult(heard.Count > 0));
        Assert.Equal(("catalogue", register.Scope.StoreId), (heard[0].Topic, heard[0].StoreId));

        // A scheduled price waits in a workflow. The process dies while it waits, and the moment passes.
        var startsAt = IsoTime.Truncate(DateTimeOffset.UtcNow.AddSeconds(5));
        var later = new SetPriceRequest(710_000, "Promotion ends", ValidFrom: startsAt);
        Assert.True(
            (await box.SendAsync(HttpMethod.Post, $"/api/prices/{product}", later, register, yaw.Token)).IsSuccessStatusCode
        );
        await Until.TrueAsync(async () => await StepAsync(database) == "schedule|waiting");
        // Long enough for the wait itself to be stored. Killed sooner it still resumes, once the 30-second lease runs out.
        await Task.Delay(1_000);
        await box.KillAsync();
        Assert.Equal("schedule|waiting", await StepAsync(database));
        await box.StartAsync();

        await Until.TrueAsync(async () => await StepAsync(database) == "start|completed", () => box.Log, seconds: 45);
        Assert.True(DateTimeOffset.UtcNow >= startsAt);
        Assert.Equal(
            "1",
            await database.OneAsync(
                "SELECT count(*) FROM audit_log WHERE command = 'price.publish' AND payload->>'phase' = 'start'"
            )
        );
        // The till's own connection comes back by itself (it retries after 0, 2, 10 and 30 seconds) and hears the next change.
        // What it missed while away it reads again on reconnecting, which ConnectedTillTests covers.
        await Until.TrueAsync(() => Task.FromResult(hub.State == HubConnectionState.Connected), () => box.Log, seconds: 60);
        heard.Clear();
        var next = new SetPriceRequest(720_000, "New delivery");
        Assert.True(
            (await box.SendAsync(HttpMethod.Post, $"/api/prices/{product}", next, register, yaw.Token)).IsSuccessStatusCode
        );
        await Until.TrueAsync(() => Task.FromResult(heard.Any(s => s.Topic == "catalogue")), () => box.Log);

        // Tills count one server: every one of these jobs ran in the process that serves the pages.
        if (OperatingSystem.IsLinux() && !await Box.ControlContainerAsync("inspect"))
            Assert.Equal("", await File.ReadAllTextAsync($"/proc/{box.Process.Id}/task/{box.Process.Id}/children"));
    }

    private static async Task<string> StepAsync(Database database) =>
        (
            await database.RowsAsync("SELECT current_step || '|' || status FROM workflow_run WHERE type = 'price.window'")
        ).SingleOrDefault() ?? "";
}
