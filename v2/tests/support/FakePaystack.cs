using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Shopper.Application.Payments;

namespace Shopper.Tests.Support;

/// <summary>Answers like Paystack over real HTTP: scripted answers per path, and a log of what it was asked.</summary>
public sealed class FakePaystack : IDisposable
{
    public const string Key = "sk_test_shop";
    public const string Secret = "whsec_shop";
    private readonly HttpListener _listener = new();
    private readonly ConcurrentQueue<(string Path, JsonNode? Body)> _asked = new();

    public FakePaystack()
    {
        Address = new Uri($"http://127.0.0.1:{Box.FreePort()}/");
        _listener.Prefixes.Add(Address.ToString());
        _listener.Start();
        _ = ServeAsync();
    }

    public Uri Address { get; }
    public PaystackSettings Settings => new(Key, Secret, Address);
    public IReadOnlyList<(string Path, JsonNode? Body)> Asked => [.. _asked];

    /// <summary>What it says to each path, by the path's start. A null answer drops the connection.</summary>
    public ConcurrentDictionary<string, Func<(int Status, string Body)?>> Answers { get; } = new();

    /// <summary>Answers about the last charge asked for, as Paystack does, unless told another amount in pesewas.</summary>
    public void Say(string path, string status, int code = 200, string extra = "", long? pesewas = null) =>
        Answers[path] = () =>
        {
            var charge = _asked.LastOrDefault(a => a.Path == "/charge").Body;
            var (reference, amount) = ((string?)charge?["reference"], pesewas ?? (long?)charge?["amount"] ?? 0);
            return (
                code,
                $$$"""{"status":true,"message":"ok","data":{"reference":"{{{reference}}}","amount":{{{amount}}},"currency":"GHS","id":77,"status":"{{{status}}}"{{{extra}}}}}"""
            );
        };

    /// <summary>A signed event, in Paystack's current form or its older one.</summary>
    public static (byte[] Body, string Header, string Value) Event(
        string kind,
        string data,
        bool older = false,
        DateTimeOffset? at = null
    )
    {
        var body = Encoding.UTF8.GetBytes($$"""{"event":"{{kind}}","data":{{data}}}""");
        if (older)
            return (body, PaystackWebhook.OlderHeader, Sign(Key, body));
        var stamp = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var signed = Sign(Secret, [.. Encoding.UTF8.GetBytes($"{stamp}."), .. body]);
        return (body, PaystackWebhook.Header, $"t={stamp},v1=whk_1:{signed}");
    }

    private static string Sign(string secret, byte[] body) =>
        Convert.ToHexStringLower(HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), body));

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
            var path = call.Request.Url!.AbsolutePath;
            using var reader = new StreamReader(call.Request.InputStream);
            var text = await reader.ReadToEndAsync();
            var request = text == "" ? null : JsonNode.Parse(text);
            _asked.Enqueue((path, request));
            var answer = Answers
                .OrderByDescending(a => a.Key.Length)
                .FirstOrDefault(a => call.Request.Url.PathAndQuery.StartsWith(a.Key, StringComparison.Ordinal))
                .Value;
            var auth =
                path.StartsWith("/merchantaccount/") || path.StartsWith("/transactions/")
                    ? $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"merchant:{Secret}"))}"
                    : $"Bearer {Key}";
            var said =
                (
                    path == "/turnstile/v0/siteverify" ? (string?)request?["secret"] == Key
                    : path == "/api/v2/sms/send" ? call.Request.Headers["api-key"] == Key
                    : call.Request.Headers["Authorization"] == auth
                )
                    ? answer?.Invoke()
                    : (401, """{"message":"Invalid key"}""");
            if (said is not { } reply)
            {
                call.Response.Abort();
                continue;
            }
            call.Response.StatusCode = reply.Item1;
            var bytes = Encoding.UTF8.GetBytes(reply.Item2);
            call.Response.ContentLength64 = bytes.Length;
            await call.Response.OutputStream.WriteAsync(bytes);
            call.Response.Close();
        }
    }

    public void Dispose() => _listener.Close();
}
