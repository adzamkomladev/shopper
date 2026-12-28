using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class CorrectionTests
{
    [Fact]
    public async Task A_payment_is_given_back_before_a_basket_is_emptied_and_no_sale_is_left_behind()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var basket = await till.Counter.ScanAsync(efua, "6034000120024");
        var card = new SaleTender(Guid.CreateVersion7(), TenderKinds.Card, 300_000) { ApprovalCode = "004512" };
        await till.Counter.PayAsync(efua, basket.Revision, card);

        var refused = await Assert.ThrowsAsync<RuleException>(() => till.Counter.EmptyAsync(efua));
        Assert.Equal("BASKET_PAID", refused.Code);
        Assert.Empty((await till.Counter.RemoveTenderAsync(efua, card.Id)).Tenders);
        Assert.Empty((await till.Counter.EmptyAsync(efua)).Quote.Lines);

        Assert.Equal("voided", await till.OneAsync("SELECT status FROM sale_draft"));
        Assert.Equal("0|0", await till.OneAsync("SELECT (SELECT count(*) FROM local_sale), (SELECT count(*) FROM outbox)"));
        Assert.Equal(
            ["till.draft.void", "till.draft.tender.remove"],
            await till.RowsAsync("SELECT command FROM till_audit ORDER BY chain_seq DESC LIMIT 2")
        );
    }
}
