using Shopper.Domain.Refunds;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

public sealed class RefundPolicyTests
{
    [Fact]
    public void An_old_sale_or_a_strict_shop_needs_a_manager()
    {
        var sale = Accounts.Sales.First().Sale;
        var none = new Dictionary<Guid, long>();
        var sold = new SoldSale(sale, sale.At, null, none, 0, 0, 0, new Dictionary<Guid, bool>());
        Assert.False(new RefundPolicy().NeedsManager(sold, sale.At.AddDays(30)));
        Assert.True(new RefundPolicy().NeedsManager(sold, sale.At.AddDays(30).AddSeconds(1)));
        Assert.True(new RefundPolicy(AlwaysAsk: true).NeedsManager(sold, sale.At));
    }
}
