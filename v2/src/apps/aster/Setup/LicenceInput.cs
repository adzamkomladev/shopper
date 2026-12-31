using System.Text.Json;
using Shopper.Application.Billing;

namespace Shopper.Apps.Aster.Setup;

internal static class LicenceInput
{
    internal static async Task<int> RunAsync(BoxLicence? licence, string[] args, string? server)
    {
        if (licence is null)
        {
            Console.Error.WriteLine("Use a box build with the licence issuer public key.");
            return 1;
        }
        try
        {
            if (args is ["licence", "check-in"])
            {
                if (string.IsNullOrWhiteSpace(server))
                {
                    Console.Error.WriteLine("Set SHOPPER_LICENCE_URL to the hosted issuer origin.");
                    return 1;
                }
                var result = await licence.CheckInAsync(PublicServices.Endpoint(server));
                if (result is not null)
                {
                    Console.Error.WriteLine(result);
                    return 1;
                }
                Console.WriteLine(licence.Read().Status);
                return 0;
            }
            if (args is ["licence", "request"])
            {
                Console.WriteLine(licence.Request());
                return 0;
            }
            if (args is ["licence", "install" or "confirm"] && Console.IsInputRedirected)
            {
                var bytes = new byte[16385];
                var count = Console.OpenStandardInput().ReadAtLeast(bytes, bytes.Length, false);
                if (count < bytes.Length && licence.Accept(bytes.AsSpan(0, count), args[1] == "confirm"))
                {
                    Console.WriteLine(licence.Read().Status);
                    return 0;
                }
                Console.Error.WriteLine("Check the issuer, box, licence and date. The supplied document was refused.");
                return 1;
            }
            Console.Error.WriteLine(
                "Use licence request, licence check-in, licence install < licence.json or licence confirm < confirmation.json."
            );
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            Console.Error.WriteLine("The licence server could not be reached. Check the connection and try again.");
        }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or JsonException
                        or InvalidOperationException
                        or FormatException
                        or OverflowException
            )
        {
            Console.Error.WriteLine("Check the machine ID, licence files and directory permissions. Keep the existing box key.");
        }
        return 1;
    }
}
