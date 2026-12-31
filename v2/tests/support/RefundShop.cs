using Shopper.Application.Refunds;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;

namespace Shopper.Tests.Support;

/// <summary>v1's recorded shop with its sales accepted, ready to take goods back.</summary>
public abstract class RefundShop : IAsyncLifetime
{
    protected Database Database { get; private set; } = null!;
    protected Shop Shop { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Database = await Database.CreateAsync(Accounts.Dump);
        Shop = new Shop(Database);
        // The recording's credit notes come from the till's next block of numbers.
        await Database.RunAsync(
            $"INSERT INTO receipt_block (org_id, device_id, start, \"end\") VALUES ('{Accounts.Register.OrgId}', '{Accounts.Register.DeviceId}', 101, 200)"
        );
        foreach (var sale in Accounts.Sales)
            await Shop.AcceptAsync(sale, Accounts.Register, Accounts.Proof);
    }

    public virtual ValueTask DisposeAsync() => Database.DisposeAsync();

    protected Task<AcceptedRefund> AcceptAsync(RefundEvent refund) =>
        new RefundAcceptance(Shop.Commands).AcceptAsync(Accounts.Register, refund, Accounts.Proof, default);

    protected async Task<string> RefusalAsync(RefundEvent refund) =>
        (await Assert.ThrowsAsync<RuleException>(() => AcceptAsync(refund))).Code;

    protected static RefundEvent Recorded(int index) => RefundEvents.Decode(Accounts.Refunds.ElementAt(index));

    protected async Task<SoldSale> SoldAsync(Guid saleId)
    {
        await using var db = await Database.Source.OpenConnectionAsync();
        return (await RefundLookup.ByIdAsync(db, Accounts.Register.OrgId, Accounts.Register.StoreId, saleId, default))!;
    }

    protected static RefundEvent Build(SoldSale sold, Guid lineId, long quantity, RefundTender tender)
    {
        var from = Recorded(0).Refund;
        var stamp = new RefundStamp(
            Guid.CreateVersion7(),
            from.OrgId,
            from.DeviceId,
            from.StoreId,
            from.BranchId,
            from.CashierId,
            from.SessionId,
            from.AppVersion,
            from.DeviceTime,
            0,
            null
        );
        return RefundBuilder.Build(sold, [new(lineId, quantity)], tender, "Spoiled", null, stamp, Settlement.RoundToTenPesewas);
    }
}
