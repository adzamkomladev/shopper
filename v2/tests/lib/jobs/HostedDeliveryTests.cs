using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Runwick.Postgres.Migrations;
using Shopper.Jobs;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

public sealed class HostedDeliveryTests
{
    [Fact]
    public async Task The_producer_stages_work_for_a_separate_worker_and_live_host()
    {
        await using var db = await Database.CreateAsync();
        await RunwickPostgresMigrations.MigrateAsync(db.ConnectionString);
        var notice = new StoreChanged(Golden.Id("orgId"), Guid.CreateVersion7(), Topics.Catalogue, 31);
        var heard = new Receiver();
        using var relay = Build(db, services =>
        {
            services.AddSingleton<ILivePublisher>(heard);
            services.AddLiveRelay();
        });
        using var producer = Build(db, services => services.AddShopperJobs(db.ConnectionString, worker: false));
        using var worker = Build(db, services =>
        {
            services.AddShopperJobs(db.ConnectionString);
            services.AddLiveNotifications();
        });

        await relay.StartAsync();
        await producer.StartAsync();
        try
        {
            await Until.TrueAsync(async () =>
                await db.OneAsync(
                    "SELECT count(*) FROM pg_stat_activity WHERE datname=current_database() AND query='LISTEN shopper_live'"
                ) == "1"
            );
            await StageAsync(db, producer, notice);
            Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM runwick.worker_instances"));
            Assert.Equal("0", await db.OneAsync("SELECT execution_count FROM runwick.jobs WHERE job_name = 'store.changed'"));

            await worker.StartAsync();
            Assert.Equal(notice, await heard.Notice.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        }
        finally
        {
            await worker.StopAsync();
            await producer.StopAsync();
            await relay.StopAsync();
        }
    }

    private static IHost Build(Database db, Action<IServiceCollection> configure)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Services.AddSingleton<NpgsqlDataSource>(db.Source);
        configure(builder.Services);
        return builder.Build();
    }

    private static async Task StageAsync(Database db, IHost producer, StoreChanged notice)
    {
        await using var connection = await db.Source.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await producer.Services.GetRequiredService<IJobOutbox>().StageAsync(notice, transaction, default);
        await transaction.CommitAsync();
    }

    private sealed class Receiver : ILivePublisher
    {
        public TaskCompletionSource<StoreChanged> Notice { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task PublishAsync(StoreChanged change, CancellationToken ct)
        {
            Notice.TrySetResult(change);
            return Task.CompletedTask;
        }
    }
}
