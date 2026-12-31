using Shopper.Application.Registers;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

public sealed class ReceiptAllocationTests
{
    [Fact]
    public async Task Racing_handshakes_allocate_once_and_a_late_handshake_cannot_rewind_the_register()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, till) = await DemoRegister.CreateAsync(database);
        var receipts = new ReceiptBlocks(shop.Commands);
        var requests = Enumerable.Range(0, 8).Select(_ => receipts.IssueAsync(till.Scope, 0, "test", default));
        var answers = await Task.WhenAll(requests);
        ReceiptBlock[] expected = [new(1, 1000), new(1001, 2000)];
        Assert.All(answers, answer => Assert.Equal(expected, answer.Blocks));
        Assert.Equal("2", await database.OneAsync("SELECT count(*) FROM receipt_block"));
        Assert.Equal("1", await IssuesAsync());

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => receipts.IssueAsync(till.Scope, 12, "test", default)));
        var rebooted = new ReceiptBlocks(new Shop(database).Commands);
        await rebooted.IssueAsync(till.Scope, 3, "test", default);
        Assert.Equal("12", await database.OneAsync("SELECT receipt_used FROM device"));
        Assert.Equal("2", await IssuesAsync());

        var extended = await rebooted.IssueAsync(till.Scope, 1000, "test", default);
        Assert.Equal([new ReceiptBlock(1001, 2000), new ReceiptBlock(2001, 3000)], extended.Blocks);
        Assert.Equal("3", await database.OneAsync("SELECT count(*) FROM receipt_block"));
        Assert.Equal("3", await IssuesAsync());

        Task<string> IssuesAsync() => database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'device.receipts.issue'");
    }
}
