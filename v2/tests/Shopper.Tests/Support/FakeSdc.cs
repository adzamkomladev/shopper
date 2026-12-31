using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Shopper.Application.Fiscal;

namespace Shopper.Tests.Support;

/// <summary>
/// Speaks v1's mock E-VAT contract over real HTTP: it signs an invoice number once, and a repeat gets the first answer
/// again. It answers calls side by side, so two at once would show.
/// </summary>
public sealed class FakeSdc : IDisposable
{
    public const string Key = "sdc_fake_key";
    private readonly HttpListener _listener = new();
    private readonly ConcurrentQueue<(string Invoice, string Payload)> _arrivals = new();
    private readonly List<string> _signed = [];
    private readonly Lock _lock = new();
    private int _active;

    public FakeSdc()
    {
        Address = new Uri($"http://127.0.0.1:{Box.FreePort()}/");
        _listener.Prefixes.Add(Address.ToString());
        _listener.Start();
        _ = ServeAsync();
    }

    public Uri Address { get; }
    public SdcSettings Settings => new(Address, Key);
    public List<(string Invoice, string Payload)> Arrivals => [.. _arrivals];
    public int MostAtOnce { get; private set; }

    /// <summary>The invoices it signed, each once, in counter order.</summary>
    public List<string> Signed
    {
        get
        {
            lock (_lock)
                return [.. _signed];
        }
    }

    /// <summary>What goes wrong with an invoice: "lost" signs it and drops the answer; a status answers just that.</summary>
    public Func<string, string?> Fault { get; set; } = _ => null;

    /// <summary>Holds every answer back until it completes, after the invoice was signed.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
            try
            {
                _ = AnswerAsync(await _listener.GetContextAsync());
            }
            catch (Exception stopped) when (stopped is HttpListenerException or ObjectDisposedException)
            {
                return;
            }
    }

    private async Task AnswerAsync(HttpListenerContext call)
    {
        lock (_lock)
            MostAtOnce = Math.Max(MostAtOnce, ++_active);
        try
        {
            using var reader = new StreamReader(call.Request.InputStream);
            var body = JsonNode.Parse(await reader.ReadToEndAsync())!;
            var invoice = body["invoiceNumber"]!.GetValue<string>();
            _arrivals.Enqueue((invoice, body["payload"]!.ToJsonString()));
            var known = (call.Request.Url!.AbsolutePath, call.Request.Headers["x-api-key"]) == ("/api/v1/invoices", Key);
            var fault = known ? Fault(invoice) : "401";
            var (status, said) = fault is null or "lost" ? (200, Sign(invoice)) : (int.Parse(fault), Refusal(fault));
            // Long enough for a second caller to overlap with this one.
            await Task.Delay(20);
            await Gate;
            if (fault == "lost")
            {
                call.Response.Abort();
                return;
            }
            call.Response.StatusCode = status;
            await call.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(said));
            lock (_lock)
                _active--;
            call.Response.Close();
            return;
        }
        catch (Exception gone) when (gone is HttpListenerException or ObjectDisposedException or IOException) { }
        lock (_lock)
            _active--;
    }

    private static string Refusal(string status) =>
        status == "422" ? """{"status":"rejected","code":"E_TIN","message":"Buyer TIN is not registered"}""" : "<html>busy";

    private string Sign(string invoice)
    {
        lock (_lock)
        {
            if (!_signed.Contains(invoice))
                _signed.Add(invoice);
            var counter = _signed.IndexOf(invoice) + 1;
            return $$"""
                {"status":"accepted","sdcId":"SDC-TEST-01","counter":{{counter}},"signature":"SIG{{counter}}",
                "qr":"https://evat.example.test/verify?n={{counter}}","signedAt":"2026-10-16T10:00:00.000Z"}
                """;
        }
    }

    public void Dispose() => _listener.Close();
}
