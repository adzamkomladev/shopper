using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Shopper.Contracts;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>T03 over HTTP: what a request without the right credential gets, on every route.</summary>
public sealed class DoorTests
{
    [Fact]
    public async Task Every_route_refuses_a_stranger_and_pages_need_their_token()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        var stranger = register with { Token = new string('0', 64) };
        var id = Guid.CreateVersion7();
        (HttpMethod Method, string Path, object? Body)[] device =
        [
            (HttpMethod.Get, "/api/devices/staff", null),
            (HttpMethod.Post, $"/api/prices/{id}", new SetPriceRequest(10_000, "x")),
            (HttpMethod.Post, "/api/cashiers/login", new LoginRequest(register.Scope.DeviceId, stranger.Token, id, "1234")),
            (HttpMethod.Post, "/api/sync/handshake", new HandshakeRequest(id, "test", Protocol.Version)),
            (HttpMethod.Post, "/api/sync/push", new PushRequest(id, Protocol.Version, [], [])),
            (HttpMethod.Get, "/api/sync/changes?cursor=0", null),
            (HttpMethod.Get, "/api/sync/snapshot", null),
            (
                HttpMethod.Post,
                "/api/sync/stock",
                new StockUpload(
                    id,
                    "x",
                    JsonSerializer.SerializeToElement(
                        new
                        {
                            v = 1,
                            id,
                            actorId = id,
                            sessionId = id,
                            kind = "count",
                            countedAt = DateTimeOffset.UtcNow,
                            lines = new[] { new { productId = id, countedThousandths = 1000 } },
                        }
                    )
                )
            ),
        ];
        foreach (var (method, path, body) in device)
        {
            foreach (var who in new[] { null, stranger })
            {
                var answer = await box.SendAsync(method, path, body, who);
                Assert.True(answer.StatusCode == HttpStatusCode.Unauthorized, $"{method} {path}: {answer.StatusCode}");
            }
        }
        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(box.Address, "/hubs/store"), o => stranger.Authorize(o.Headers))
            .Build();
        await using var _ = hub;
        var closed = new TaskCompletionSource();
        hub.Closed += _ =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };
        try
        {
            await hub.StartAsync();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception refused) when (refused is not TimeoutException) { }
        Assert.Equal(HubConnectionState.Disconnected, hub.State);

        foreach (var page in new[] { "/", "/products", "/checkout", "/sales", $"/sales/{id}" })
        {
            var answer = await box.Http.GetAsync(page);
            Assert.Equal((HttpStatusCode.Redirect, "/sign-in"), (answer.StatusCode, answer.Headers.Location!.AbsolutePath));
        }
    }

    [Fact]
    public async Task A_cashier_sees_only_a_cashiers_pages()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var browser = new Browser(box.Address);

        var wrong = await browser.PostAsync("/sign-in", new { email = "efua@makola.test", password = "nope" });
        Assert.Contains("do not match", wrong);
        await browser.PostAsync("/sign-in", new { email = "efua@makola.test", password = "makola-cashier" });
        Assert.Equal(HttpStatusCode.OK, await browser.StatusAsync("/checkout"));
        // A form on another site can send the cookies but never the token.
        await browser.PostAsync("/sign-out", new { }, forged: true);
        Assert.Equal(HttpStatusCode.OK, await browser.StatusAsync("/checkout"));
        Assert.Equal(HttpStatusCode.Forbidden, await browser.StatusAsync("/sales"));
        var product = await database.OneAsync("SELECT id FROM product LIMIT 1");
        await browser.PostAsync($"/products/{product}/price", new { amount = "1.00", reason = "mine" });
        await browser.PostAsync(
            "/checkout/register",
            new { branchId = await database.OneAsync("SELECT id FROM branch"), name = "Mine" }
        );
        // Money onto an account without a drawer behind it is the office's to take.
        var customer = await database.OneAsync("SELECT id FROM customer LIMIT 1");
        await browser.PostAsync(
            $"/customers/{customer}/payments",
            new
            {
                id = Guid.CreateVersion7(),
                amount = "100.00",
                method = "cash",
            }
        );
        Assert.Equal(
            "0|1|0",
            await database.OneAsync(
                "SELECT concat_ws('|', (SELECT count(*) FROM audit_log WHERE command = 'price.set'), (SELECT count(*) FROM device), (SELECT count(*) FROM credit_entry))"
            )
        );

        // Deactivated: the cookie still in the browser opens nothing.
        await database.RunAsync("UPDATE member SET deactivated_at = now()");
        Assert.Equal(HttpStatusCode.Redirect, await browser.StatusAsync("/checkout"));
    }
}
