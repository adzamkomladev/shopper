using System.Net;
using Shopper.Contracts;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>T19: an unsupported client stops before consuming changes or replacing its pending work.</summary>
public sealed class CompatibilityTests
{
    [Fact]
    public async Task A_v1_register_reaches_the_root_handshake_and_change_feed()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        var id = Guid.CreateVersion7();
        var answer = await box.SendAsync(
            HttpMethod.Post,
            "/sync/handshake",
            new HandshakeRequest(id, "v1", Protocol.Version),
            register
        );
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Contains(id.ToString(), await answer.Content.ReadAsStringAsync());

        using var request = new HttpRequestMessage(HttpMethod.Get, "/sync/changes?cursor=0&limit=500&bootstrapped=false");
        var headers = new Dictionary<string, string>();
        register.Authorize(headers);
        foreach (var (name, value) in headers)
            request.Headers.Add(name, value);
        request.Headers.Add(Protocol.Header, Protocol.Version.ToString());
        Assert.Equal(HttpStatusCode.OK, (await box.Http.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task A_v1_register_signs_in_with_its_existing_email_and_password()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/cashiers/login");
        request.Headers.Add("X-Shopper-Org", register.Scope.OrgId.ToString());
        request.Content = new StringContent(
            $$"""{"deviceId":"{{register.Scope.DeviceId}}","deviceToken":"{{register.Token}}","email":"efua@makola.test","password":"makola-cashier"}""",
            System.Text.Encoding.UTF8,
            "application/json"
        );
        var answer = await box.Http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Contains("efua", await answer.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/api/sync/changes?cursor=0")]
    [InlineData("/api/sync/snapshot")]
    public async Task A_newer_protocol_is_refused_before_any_pull(string path)
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        var headers = new Dictionary<string, string>();
        register.Authorize(headers);
        foreach (var (name, value) in headers)
            request.Headers.Add(name, value);
        request.Headers.Add(Protocol.Header, (Protocol.Version + 1).ToString());

        var answer = await box.Http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
    }
}
