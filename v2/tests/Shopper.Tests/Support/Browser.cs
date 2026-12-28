using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Shopper.Tests.Support;

/// <summary>Speaks to the pages as the Inertia client does, cookies and CSRF token included.</summary>
public sealed class Browser : IDisposable
{
    private readonly CookieContainer _cookies = new();
    private readonly HttpClient _http;

    public Browser(Uri address)
    {
        _http = new HttpClient(new HttpClientHandler { CookieContainer = _cookies, AllowAutoRedirect = false })
        {
            BaseAddress = address,
        };
        _http.DefaultRequestHeaders.Accept.ParseAdd("text/html, application/xhtml+xml");
    }

    public async Task<HttpStatusCode> StatusAsync(string path) => (await _http.GetAsync(path)).StatusCode;

    public Task<string> ReadAsync(string path) => _http.GetStringAsync(path);

    /// <summary>Posts a form and returns the page it leads to.</summary>
    public async Task<string> PostAsync(string path, object form, bool forged = false)
    {
        await _http.GetAsync("/sign-in");
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(form, options: JsonSerializerOptions.Web),
        };
        request.Headers.Add("X-Inertia", "true");
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        request.Headers.Referrer = new Uri(_http.BaseAddress!, "/sign-in");
        if (!forged)
            request.Headers.Add(
                "X-XSRF-TOKEN",
                Uri.UnescapeDataString(_cookies.GetCookies(_http.BaseAddress!)["XSRF-TOKEN"]!.Value)
            );
        var answer = await _http.SendAsync(request);
        // Every page renews the CSRF token, so the next form needs the page itself, not a redirect on the way.
        while (answer.Headers.Location is { } next)
            answer = await _http.GetAsync(next);
        return await answer.Content.ReadAsStringAsync();
    }

    public void Dispose() => _http.Dispose();
}
