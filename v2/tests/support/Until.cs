using System.Diagnostics;

namespace Shopper.Tests.Support;

public static class Until
{
    /// <summary>Waits for something another process does. A connection refused on the way counts as "not yet".</summary>
    public static async Task TrueAsync(Func<Task<bool>> reached, Func<string>? why = null, int seconds = 20)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (await reached())
                    return;
            }
            catch (HttpRequestException) { }
            if (watch.Elapsed.TotalSeconds > seconds)
                Assert.Fail(why?.Invoke() ?? $"Nothing happened within {seconds} seconds.");
            await Task.Delay(50);
        }
    }
}
