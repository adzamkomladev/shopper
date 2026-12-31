using System.Text.Json;
using System.Text.Json.Serialization;
using Shopper.Application.Setup;
using Shopper.Domain;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Setup;

internal sealed record SetupInput(string? ShopName, string? ShopCode, string? Name, string? Email, string? Password, string? Pin)
{
    internal static async Task<int> RunAsync(CommandRunner commands, CancellationToken ct)
    {
        if (!Console.IsInputRedirected)
        {
            Console.Error.WriteLine(
                "Supply the setup document through standard input. Keep credentials out of command arguments."
            );
            return 1;
        }
        try
        {
            var bytes = new byte[8193];
            var count = await Console.OpenStandardInput().ReadAtLeastAsync(bytes, bytes.Length, false, ct);
            if (count == bytes.Length)
                throw new JsonException();
            var data = JsonSerializer.Deserialize(bytes.AsSpan(0, count), SetupJson.Default.SetupInput)
                ?? throw new JsonException();
            await Standalone.CreateAsync(
                commands,
                new(data.Name, data.Email, data.ShopName, data.ShopCode, "box"),
                data.Password,
                data.Pin,
                Build.Version,
                ct
            );
            Console.WriteLine("Shop created. Start the server and sign in as the owner.");
            return 0;
        }
        catch (JsonException)
        {
            Console.Error.WriteLine("Provide a JSON document with shopName, shopCode, name, email, password and pin.");
        }
        catch (RuleException refusal)
        {
            Console.Error.WriteLine(refusal.Message);
        }
        return 1;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SetupInput))]
internal partial class SetupJson : JsonSerializerContext;
