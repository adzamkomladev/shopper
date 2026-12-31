using System.Diagnostics;

namespace Shopper.Tests.Support;

internal static class HostProcess
{
    internal static Process Start(
        Database database,
        Uri? paystack,
        Uri? sdc,
        Dictionary<string, string> settings,
        string binary,
        params string[] arguments
    )
    {
        var start = new ProcessStartInfo(binary, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        start.Environment["SHOPPER_DATABASE"] = database.ConnectionString;
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        if (paystack is not null)
        {
            start.Environment["SHOPPER_PAYSTACK_KEY"] = FakePaystack.Key;
            start.Environment["SHOPPER_PAYSTACK_WEBHOOK_SECRET"] = FakePaystack.Secret;
            start.Environment["SHOPPER_PAYSTACK_ADDRESS"] = paystack.ToString();
        }
        if (sdc is not null)
        {
            start.Environment["SHOPPER_SDC_URL"] = sdc.ToString();
            start.Environment["SHOPPER_SDC_KEY"] = FakeSdc.Key;
        }
        foreach (var setting in settings)
            start.Environment[setting.Key] = setting.Value;
        return Process.Start(start)!;
    }
}
