using System.Collections.Concurrent;
using System.Net;

namespace Shopper.Tests.Support;

/// <summary>Isolated private object store for evidence uploaded through signed grants.</summary>
public sealed class OfficeBucket : IDisposable
{
    private readonly HttpListener _server = new();
    private readonly ConcurrentDictionary<string, byte[]> _files = new();

    public OfficeBucket(Box box)
    {
        var address = new Uri($"http://127.0.0.1:{Box.FreePort()}/");
        _server.Prefixes.Add(address.ToString());
        _server.Start();
        _ = ServeAsync();
        box.Settings["SHOPPER_RECEIPTS_ENDPOINT"] = address.ToString();
        box.Settings["SHOPPER_RECEIPTS_REGION"] = "auto";
        box.Settings["SHOPPER_RECEIPTS_BUCKET"] = "receipts";
        box.Settings["SHOPPER_RECEIPTS_ACCESS"] = "testaccess";
        box.Settings["SHOPPER_RECEIPTS_SECRET"] = "testsecret";
    }

    public void Put(Guid org, Guid id, byte[] bytes) => _files[$"/receipts/{org}/receipts/kyb/{id}"] = bytes;

    private async Task ServeAsync()
    {
        while (_server.IsListening)
            try
            {
                var call = await _server.GetContextAsync();
                using var reply = call.Response;
                var request = call.Request;
                var path = request.Url!.AbsolutePath;
                reply.Headers["Access-Control-Allow-Origin"] = "*";
                reply.Headers["Access-Control-Allow-Methods"] = "PUT, GET, OPTIONS";
                reply.Headers["Access-Control-Allow-Headers"] = "content-type";
                if (request.HttpMethod == "OPTIONS")
                    reply.StatusCode = 200;
                else if (request.QueryString["X-Amz-Signature"] is null)
                    reply.StatusCode = 403;
                else if (request.HttpMethod == "PUT")
                {
                    using var data = new MemoryStream();
                    await request.InputStream.CopyToAsync(data);
                    _files[path] = data.ToArray();
                }
                else if (request.HttpMethod == "GET" && _files.TryGetValue(path, out var file))
                {
                    reply.ContentLength64 = file.Length;
                    await reply.OutputStream.WriteAsync(file);
                }
                else
                    reply.StatusCode = 404;
            }
            catch (Exception) when (!_server.IsListening)
            {
                return;
            }
    }

    public void Dispose() => _server.Close();
}
