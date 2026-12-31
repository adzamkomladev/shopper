using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

public static class LiveNotifications
{
    internal const string Channel = "shopper_live";

    /// <summary>Send live hints from the worker process to the SignalR service through PostgreSQL.</summary>
    public static void AddLiveNotifications(this IServiceCollection services) =>
        services.AddSingleton<ILivePublisher, PostgresLivePublisher>();

    /// <summary>Relay notifications to this host's ILivePublisher, which owns the connected clients.</summary>
    public static void AddLiveRelay(this IServiceCollection services) => services.AddHostedService<LiveRelay>();
}

internal sealed class PostgresLivePublisher(NpgsqlDataSource source) : ILivePublisher
{
    public async Task PublishAsync(StoreChanged change, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        var payload = JsonSerializer.Serialize(change, LiveJson.Default.StoreChanged);
        await connection.ExecuteAsync($"SELECT pg_notify({LiveNotifications.Channel}, {payload})", ct);
    }
}

internal sealed partial class LiveRelay(NpgsqlDataSource source, ILivePublisher publisher, ILogger<LiveRelay> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(stoppingToken);
            }
            catch (NpgsqlException error) when (!stoppingToken.IsCancellationRequested)
            {
                Dropped(error);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        var pending = new Queue<string>();
        connection.Notification += Receive;
        try
        {
            // Channel identifiers are fixed because PostgreSQL does not accept a LISTEN parameter.
            await using var command = new NpgsqlCommand("LISTEN " + LiveNotifications.Channel, connection);
            await command.ExecuteNonQueryAsync(ct);
            while (!ct.IsCancellationRequested)
            {
                while (pending.TryDequeue(out var payload))
                    if (Read(payload) is { } change)
                        await publisher.PublishAsync(change, ct);
                await connection.WaitAsync(ct);
            }
        }
        finally
        {
            connection.Notification -= Receive;
        }

        void Receive(object sender, NpgsqlNotificationEventArgs args) => pending.Enqueue(args.Payload);
    }

    private StoreChanged? Read(string payload)
    {
        try
        {
            return JsonSerializer.Deserialize(payload, LiveJson.Default.StoreChanged);
        }
        catch (JsonException)
        {
            InvalidNotice();
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The live notification listener lost PostgreSQL and will reconnect.")]
    private partial void Dropped(Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ignoring an invalid store notification.")]
    private partial void InvalidNotice();
}

[JsonSourceGenerationOptions(RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(StoreChanged))]
internal sealed partial class LiveJson : JsonSerializerContext;
