using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shopper.Jobs;
using Shopper.Persistence.Commands;

namespace Shopper.Tests.Support;

/// <summary>Stage a command for the running box. No background service starts in the test process.</summary>
public sealed class JobProducer : IDisposable
{
    private readonly IHost _host;
    public CommandRunner Commands { get; }

    public JobProducer(Database db)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Services.AddShopperJobs(db.ConnectionString);
        _host = builder.Build();
        Commands = new CommandRunner(db.Source, _host.Services.GetRequiredService<IJobOutbox>());
    }

    public void Dispose() => _host.Dispose();
}
