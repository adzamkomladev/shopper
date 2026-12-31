using System.Net;

namespace Shopper.Tests.Support;

/// <summary>A private object store. The optional loopback RustFS fixture also checks the actual signature.</summary>
public sealed class ReceiptBucket : IDisposable
{
    private readonly HttpListener _server = new();
    public byte[]? File { get; private set; }
    public bool LeakedDeviceKey { get; private set; }
    public string? Path { get; private set; }
    public bool Real { get; }

    internal void Put(string path, byte[] bytes) => (Path, File) = (path, bytes);

    public ReceiptBucket(Box box, string region)
    {
        var address = new Uri($"http://127.0.0.1:{Box.FreePort()}/");
        if (region == "us-east-1" && Environment.GetEnvironmentVariable("SHOPPER_TEST_RUSTFS") is { } local)
        {
            address = new Uri(local);
            Assert.True(address.IsLoopback);
            Real = true;
        }
        else
        {
            _server.Prefixes.Add(address.ToString());
            _server.Start();
            _ = ServeAsync();
        }
        box.Settings["SHOPPER_RECEIPTS_ENDPOINT"] = address.ToString();
        box.Settings["SHOPPER_RECEIPTS_REGION"] = region;
        box.Settings["SHOPPER_RECEIPTS_BUCKET"] = "receipts";
        box.Settings["SHOPPER_RECEIPTS_ACCESS"] = "testaccess";
        box.Settings["SHOPPER_RECEIPTS_SECRET"] = "testsecret";
    }

    private async Task ServeAsync()
    {
        while (_server.IsListening)
            try
            {
                var call = await _server.GetContextAsync();
                using var reply = call.Response;
                var request = call.Request;
                LeakedDeviceKey |= request.Headers["Authorization"] is not null;
                if (request.QueryString["X-Amz-Signature"] is null)
                    reply.StatusCode = 403;
                else if (request.HttpMethod == "PUT")
                {
                    using var data = new MemoryStream();
                    await request.InputStream.CopyToAsync(data);
                    File = data.ToArray();
                    Path = request.Url!.AbsolutePath;
                }
                else if (request.HttpMethod == "GET" && request.Url!.AbsolutePath == Path && File is not null)
                {
                    reply.ContentLength64 = File.Length;
                    await reply.OutputStream.WriteAsync(File);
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
