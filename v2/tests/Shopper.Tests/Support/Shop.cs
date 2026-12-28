using Npgsql;
using Shopper.Application.Registers;
using Shopper.Application.Sales;
using Shopper.Contracts;
using Shopper.Domain.Sales;
using Shopper.Persistence.Commands;

namespace Shopper.Tests.Support;

/// <summary>What commands stage, kept in memory: these tests stop at the transaction, not at the worker.</summary>
public sealed class RecordingOutbox : IJobOutbox
{
    public List<StoreChanged> Changes { get; } = [];
    public List<(Guid PriceId, DateTimeOffset StartsAt)> Windows { get; } = [];

    public Task StageAsync(StoreChanged change, NpgsqlTransaction transaction, CancellationToken ct)
    {
        Changes.Add(change);
        return Task.CompletedTask;
    }

    public Task StartPriceWindowAsync(
        Guid orgId,
        Guid priceId,
        DateTimeOffset startsAt,
        NpgsqlTransaction transaction,
        CancellationToken ct
    )
    {
        Windows.Add((priceId, startsAt));
        return Task.CompletedTask;
    }
}

/// <summary>v2's commands over one golden database, called as the API calls them.</summary>
public sealed class Shop(Database database)
{
    public RecordingOutbox Outbox { get; } = new();
    public CommandRunner Commands => new(database.Source, Outbox);

    public static RegisterScope Register { get; } =
        new(Golden.Id("orgId"), Golden.Id("deviceId"), Golden.Id("branchId"), Golden.Id("storeId"));

    public Task<AcceptedSale> AcceptAsync(SaleEvent sale, RegisterScope? register = null, string? proof = null) =>
        new SaleAcceptance(Commands).AcceptAsync(register ?? Register, sale, proof ?? Golden.Proof, CancellationToken.None);

    public Task<AcceptedSale> AcceptAsync(GoldenSale sale) => AcceptAsync(SaleEvents.Decode(sale.Event));
}
