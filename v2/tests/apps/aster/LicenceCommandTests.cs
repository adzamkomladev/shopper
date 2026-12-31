using System.Diagnostics;

namespace Shopper.Tests.BoxProcess;

public sealed class LicenceCommandTests
{
    [Fact]
    public async Task Offline_first_boot_request_is_persistent_without_a_database()
    {
        var binary = Environment.GetEnvironmentVariable("SHOPPER_LICENCE_CLI_BOX");
        Assert.SkipUnless(binary is not null, "Set SHOPPER_LICENCE_CLI_BOX to a box built with the test issuer.");
        var directory = Path.Combine(Path.GetTempPath(), $"shopper-licence-command-{Guid.CreateVersion7()}");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "machine-id"), "offline test machine");
        try
        {
            var first = await RunAsync(binary!, directory, null, "licence", "request");
            Assert.Equal(0, first.ExitCode);
            Assert.NotEmpty(first.Output.Trim());
            var second = await RunAsync(binary!, directory, null, "licence", "request");
            Assert.Equal(0, second.ExitCode);
            Assert.Equal(first.Output.Trim(), second.Output.Trim());
            Assert.True(File.Exists(Path.Combine(directory, "box.key")));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Offline_install_and_confirmation_reject_forgery_without_replacing_active_files()
    {
        var binary = Environment.GetEnvironmentVariable("SHOPPER_LICENCE_CLI_BOX");
        var script = Environment.GetEnvironmentVariable("SHOPPER_LICENCE_COMMAND_FIXTURE");
        var key = Environment.GetEnvironmentVariable("SHOPPER_LICENCE_TEST_KEY");
        Assert.SkipUnless(
            binary is not null && script is not null && key is not null,
            "Set the pinned box, fixture script and ephemeral issuer key."
        );
        var directory = Path.Combine(Path.GetTempPath(), $"shopper-licence-command-{Guid.CreateVersion7()}");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "machine-id"), "offline test machine");
        try
        {
            var request = await RunAsync(binary!, directory, null, "licence", "request");
            Assert.Equal(0, request.ExitCode);
            var requestFile = Path.Combine(directory, "request");
            await File.WriteAllTextAsync(requestFile, request.Output.Trim());
            using var generator = Process.Start(
                new ProcessStartInfo("vpx") { ArgumentList = { script!, key!, requestFile, directory } }
            )!;
            await generator.WaitForExitAsync();
            Assert.Equal(0, generator.ExitCode);
            async Task<(int ExitCode, string Output)> Import(string action, string file) =>
                await RunAsync(binary!, directory, await File.ReadAllTextAsync(Path.Combine(directory, file)), "licence", action);
            Assert.Equal(0, (await Import("install", "valid.json")).ExitCode);
            var installed = await File.ReadAllTextAsync(Path.Combine(directory, "licence.json"));
            Assert.NotEqual(0, (await Import("install", "machine.json")).ExitCode);
            Assert.NotEqual(0, (await Import("install", "forged.json")).ExitCode);
            Assert.Equal(installed, await File.ReadAllTextAsync(Path.Combine(directory, "licence.json")));
            Assert.False(File.Exists(Path.Combine(directory, "confirmation.json")));
            var accepted = await Import("confirm", "incoming-confirmation.json");
            Assert.Equal(0, accepted.ExitCode);
            Assert.Contains("Box active", accepted.Output);
            var confirmation = await File.ReadAllTextAsync(Path.Combine(directory, "confirmation.json"));
            Assert.NotEqual(0, (await Import("confirm", "older-confirmation.json")).ExitCode);
            Assert.NotEqual(0, (await Import("confirm", "forged-confirmation.json")).ExitCode);
            Assert.Equal(confirmation, await File.ReadAllTextAsync(Path.Combine(directory, "confirmation.json")));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(
        string binary,
        string directory,
        string? input,
        params string[] args
    )
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(binary)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args)
            process.StartInfo.ArgumentList.Add(arg);
        process.StartInfo.Environment["SHOPPER_DATABASE"] =
            "Host=127.0.0.1;Port=1;Database=unavailable;Username=test;Password=test;Timeout=2";
        process.StartInfo.Environment["SHOPPER_LICENCE_DIR"] = directory;
        process.StartInfo.Environment["SHOPPER_MACHINE_ID_FILE"] = Path.Combine(directory, "machine-id");
        process.Start();
        if (input is not null)
            await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            await process.WaitForExitAsync();
            return (-1, await output);
        }
        return (process.ExitCode, await output);
    }
}
