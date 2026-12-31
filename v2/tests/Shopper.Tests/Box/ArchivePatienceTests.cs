using System.IO.Compression;
using System.Net;
using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ArchivePatienceTests
{
    [Fact]
    public async Task Native_download_waits_for_a_slow_archive_and_receives_its_exact_bytes()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
            await writer.WriteAsync("{\"version\":1}");
        var expected = buffer.ToArray();
        var address = new Uri($"http://127.0.0.1:{Box.FreePort()}/");
        using var listener = new HttpListener();
        listener.Prefixes.Add(address.ToString());
        listener.Start();
        using var stop = new CancellationTokenSource();
        var job = Guid.CreateVersion7();
        var server = ServeAsync();
        try
        {
            using var client = new ShopClient(address, new ServerTrust(null));
            var actual = await client.DownloadExportAsync(job, "test-proof");
            Assert.Equal(expected, actual);
            await server;
        }
        finally
        {
            await stop.CancelAsync();
            listener.Stop();
        }
        return;

        async Task ServeAsync()
        {
            var request = await listener.GetContextAsync();
            Assert.Equal($"/api/manage/exports/{job}", request.Request.Url!.AbsolutePath);
            Assert.Equal("test-proof", request.Request.Headers[Protocol.SessionHeader]);
            await Task.Delay(TimeSpan.FromSeconds(21), stop.Token);
            request.Response.ContentType = "application/zip";
            request.Response.ContentLength64 = expected.Length;
            await request.Response.OutputStream.WriteAsync(expected, stop.Token);
            request.Response.Close();
        }
    }
}
