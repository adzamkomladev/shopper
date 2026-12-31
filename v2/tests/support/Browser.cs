using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Shopper.Tests.Support;

/// <summary>Speaks to the pages as the Inertia client does, cookies and CSRF token included.</summary>
public sealed class Browser : IDisposable
{
    private readonly CookieContainer _cookies = new();
    private readonly HttpClient _http;

    public Browser(Uri address, DelegatingHandler? transport = null)
    {
        var handler = new HttpClientHandler { CookieContainer = _cookies, AllowAutoRedirect = false };
        if (transport is not null)
            transport.InnerHandler = handler;
        _http = new HttpClient((HttpMessageHandler?)transport ?? handler) { BaseAddress = address };
        _http.DefaultRequestHeaders.Accept.ParseAdd("text/html, application/xhtml+xml");
    }

    public async Task RegisterAsync(Database db, string name)
    {
        await PostAsync(
            "/sign-in",
            new
            {
                shopCode = "makola",
                email = "ama@makola.test",
                password = "makola-owner",
            }
        );
        var branchId = await db.OneAsync("SELECT id FROM branch LIMIT 1");
        await PostAsync("/checkout/register", new { branchId, name });
    }

    public async Task<Guid> ScanAsync()
    {
        var page = WebUtility.HtmlDecode(await PostAsync("/checkout/lines", new { code = WebCounter.Milo }));
        const string start = "\"basket\":{\"id\":\"";
        Assert.Contains(start, page);
        return Guid.Parse(page.AsSpan(page.IndexOf(start, StringComparison.Ordinal) + start.Length, 36));
    }

    public Task<string> ChargeAsync(Guid basketId) =>
        PostAsync(
            "/checkout/charge",
            new
            {
                basketId,
                revision = 1,
                method = "cash",
                received = "70",
            }
        );

    public void Challenge(string token)
    {
        _http.DefaultRequestHeaders.Remove("X-Shopper-Challenge");
        _http.DefaultRequestHeaders.Add("X-Shopper-Challenge", token);
    }

    public Task<HttpResponseMessage> GetAsync(string path) => _http.GetAsync(path);

    public async Task<HttpStatusCode> StatusAsync(string path) => (await _http.GetAsync(path)).StatusCode;

    public Task<string> ReadAsync(string path) => _http.GetStringAsync(path);

    /// <summary>Posts a form and returns the page it leads to.</summary>
    public async Task<string> PostAsync(string path, object form, bool forged = false)
    {
        var entry = path.StartsWith("/shop/", StringComparison.Ordinal) ? "/" : "/sign-in";
        using var entryPage = await _http.GetAsync(entry);
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(form, options: JsonSerializerOptions.Web),
        };
        request.Headers.Add("X-Inertia", "true");
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        request.Headers.Referrer = new Uri(
            _http.BaseAddress!,
            path.StartsWith("/checkout/", StringComparison.Ordinal) ? "/checkout" : entry
        );
        if (!forged)
        {
            var token = _cookies.GetCookies(_http.BaseAddress!)["XSRF-TOKEN"];
            Assert.True(token is not null, $"No CSRF cookie from GET {entry}. HTTP {(int)entryPage.StatusCode}.");
            request.Headers.Add("X-XSRF-TOKEN", Uri.UnescapeDataString(token.Value));
        }
        var answer = await _http.SendAsync(request);
        // Every page renews the CSRF token, so the next form needs the page itself, not a redirect on the way.
        while (answer.Headers.Location is { } next)
            answer = await _http.GetAsync(next);
        return await answer.Content.ReadAsStringAsync();
    }

    public void Dispose() => _http.Dispose();
}
