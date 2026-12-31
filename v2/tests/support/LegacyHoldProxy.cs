using System.Net;
using System.Text.Json.Nodes;

namespace Shopper.Tests.Support;

/// <summary>Simulates a box predating the confirmedAt field while retaining its real hold transaction.</summary>
public sealed class LegacyHoldProxy : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly HttpClient _client = new();
    private readonly Uri _box;
    private int _holds;

    public LegacyHoldProxy(Uri box)
    {
        _box = box;
        Address = new Uri($"http://127.0.0.1:{Box.FreePort()}/");
        _listener.Prefixes.Add(Address.ToString());
        _listener.Start();
        _ = ServeAsync();
    }

    public Uri Address { get; }
    public int Holds => Volatile.Read(ref _holds);

    public void Dispose()
    {
        _listener.Close();
        _client.Dispose();
    }

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext call;
            try
            {
                call = await _listener.GetContextAsync();
            }
            catch (Exception stopped) when (stopped is HttpListenerException or ObjectDisposedException)
            {
                return;
            }
            _ = HandleAsync(call);
        }
    }

    private async Task HandleAsync(HttpListenerContext call)
    {
        try
        {
            await ForwardAsync(call);
        }
        catch (Exception)
        {
            call.Response.StatusCode = 502;
            call.Response.Close();
        }
    }

    private async Task ForwardAsync(HttpListenerContext call)
    {
        using var request = new HttpRequestMessage(
            new HttpMethod(call.Request.HttpMethod),
            new UriBuilder(_box) { Path = call.Request.Url!.AbsolutePath, Query = call.Request.Url.Query }.Uri
        );
        if (call.Request.HasEntityBody)
        {
            request.Content = new StreamContent(call.Request.InputStream);
            if (call.Request.ContentType is { } contentType)
                request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }
        foreach (var key in call.Request.Headers.AllKeys)
        {
            if (key is not null && key is not ("Host" or "Content-Length" or "Content-Type"))
                request.Headers.TryAddWithoutValidation(key, call.Request.Headers.GetValues(key) ?? []);
        }
        using var response = await _client.SendAsync(request);
        var body = await response.Content.ReadAsByteArrayAsync();
        if (call.Request.Url!.AbsolutePath == "/api/sync/customers/holds" && response.IsSuccessStatusCode)
        {
            var json = JsonNode.Parse(body)!.AsObject();
            if (json.Remove("confirmedAt"))
                Interlocked.Increment(ref _holds);
            body = System.Text.Encoding.UTF8.GetBytes(json.ToJsonString());
        }
        call.Response.StatusCode = (int)response.StatusCode;
        call.Response.ContentType = response.Content.Headers.ContentType?.ToString();
        call.Response.ContentLength64 = body.Length;
        await call.Response.OutputStream.WriteAsync(body);
        call.Response.Close();
    }
}
