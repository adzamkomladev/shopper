using System.Text.Json;
using Shopper.Application.Customers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>What a refund hands back, whichever way the goods come in and whatever happened to the account meanwhile.</summary>
public sealed class RefundMoneyTests : RefundShop
{
    /// <summary>1.25 returned in two halves pays 0.60, then 0.70. v1 refused the second as rounded by too much.</summary>
    [Fact]
    public async Task The_second_half_of_a_cash_refund_may_round_by_more_than_five_pesewas()
    {
        var sale = Accounts.Sales.Single(s => s.Sale.Totals.Gross == 12_500).Sale;
        var paid = new List<long>();
        for (var half = 0; half < 2; half++)
        {
            var refund = Build(await SoldAsync(sale.Id), sale.Lines[0].Id, 500, new RefundTender(TenderKinds.Cash));
            await AcceptAsync(refund);
            paid.Add(refund.Refund.Total);
        }

        Assert.Equal([6_000, 7_000], paid);
        Assert.Equal(sale.Total, paid.Sum());
        var sold = await SoldAsync(sale.Id);
        Assert.False(sold.Returnable(sale.Lines[0]));
        Assert.Equal((12_500, 0), (sold.CashRefunded, sold.Left(sale.Lines[0])));
    }

    /// <summary>A third each time is 3.996, 3.996 and 4.008. Rounded alone they would come to a pesewa more than was paid.</summary>
    [Fact]
    public async Task A_wallet_gets_back_exactly_what_it_paid_however_the_goods_return()
    {
        var sale = Accounts.Sales.Single(s => s.Sale.Tenders.Any(t => t.Kind == TenderKinds.Momo)).Sale;
        foreach (var quantity in (int[])[333, 333, 334])
            await AcceptAsync(
                Build(await SoldAsync(sale.Id), sale.Lines[0].Id, quantity, new RefundTender(TenderKinds.Momo, "0241234567"))
            );
        Assert.Equal("120000", await Database.OneAsync("SELECT sum(amount) FROM payment_refund"));
    }

    [Fact]
    public async Task Nothing_is_sent_to_a_wallet_for_a_sale_paid_in_cash()
    {
        var sale = Accounts.Sales.Single(s => s.Sale.Totals.Gross == 12_500).Sale;
        var refund = Build(await SoldAsync(sale.Id), sale.Lines[0].Id, 500, new RefundTender(TenderKinds.Momo, "0241234567"));
        Assert.Equal("REFUND_EXCEEDS_TENDER", await RefusalAsync(refund));
        Assert.Equal("0", await Database.OneAsync("SELECT count(*) FROM refund"));
    }

    [Fact]
    public async Task Points_that_already_lapsed_are_not_taken_back_again()
    {
        await Database.RunAsync("UPDATE org SET loyalty_expiry_days = 1, credit_interest_bps = 0");
        var upkeep = new AccountUpkeep(Shop.Commands, Database.Source);
        var context = new CommandContext(Accounts.Register.OrgId, "test");
        await upkeep.PostDueAsync(context, Accounts.Business, DateTimeOffset.UtcNow.AddYears(2), default);
        const string Points = "SELECT sum(points) FROM loyalty_entry WHERE customer_id = ";
        var before = await Database.OneAsync($"{Points}'{Accounts.Business}'");

        await AcceptAsync(Recorded(0));

        Assert.Equal(before, await Database.OneAsync($"{Points}'{Accounts.Business}'"));
        // The entry's own books still balance.
        Assert.Equal("0", await Database.OneAsync("SELECT sum(amount) FROM journal_line"));
    }

    /// <summary>v1 tills could ask a manager elsewhere. What was approved then still uploads, once.</summary>
    [Fact]
    public async Task A_refund_approved_from_elsewhere_uses_its_approval_once()
    {
        await Database.GrantAsync("refund.approve");
        var (first, second) = (Recorded(3), Recorded(4));
        var approval = await ApprovedElsewhere.AddAsync(
            Database,
            Accounts.Register,
            Accounts.CashierId,
            "refund",
            first.Refund.Totals.Gross,
            first.Refund.OriginalSaleId
        );
        RefundEvent With(RefundEvent refund) =>
            refund with
            {
                Refund = refund.Refund with { ApprovalId = approval, ApproverId = Accounts.CashierId },
            };

        Assert.Equal("APPROVAL", await RefusalAsync(With(Recorded(5))));
        Assert.Equal("APPROVAL", await RefusalAsync(With(first) with { Refund = With(first).Refund with { ApproverId = null } }));
        await AcceptAsync(With(first));
        await AcceptAsync(With(first));
        Assert.Equal("APPROVAL", await RefusalAsync(With(second)));
        Assert.Equal(
            first.Refund.Id.ToString(),
            await Database.OneAsync($"SELECT consumed_by FROM approval_request WHERE id = '{approval}'")
        );
    }

    [Fact]
    public void A_document_without_its_contents_is_refused_like_any_other_bad_one()
    {
        static JsonElement Read(string json) => JsonSerializer.Deserialize<JsonElement>(json);
        var refund = Read("""{"v":1,"type":"refund.recorded"}""");
        var sale = Read("""{"v":5,"type":"sale.recorded","sale":{"lines":[null]}}""");
        Assert.Equal("INVALID_EVENT", Assert.Throws<RuleException>(() => RefundEvents.Decode(refund)).Code);
        Assert.Equal("INVALID_EVENT", Assert.Throws<RuleException>(() => SaleEvents.Decode(sale)).Code);
    }

    /// <summary>A v1 till takes an answer that names both outcomes for no answer, and sends the refund for ever.</summary>
    [Fact]
    public void An_answer_about_a_refund_names_one_outcome()
    {
        var accepted = new RefundReply(Guid.NewGuid(), new AcceptedRefund(Guid.NewGuid(), DateTimeOffset.UtcNow, 100));
        Assert.DoesNotContain("rejected", JsonSerializer.Serialize(accepted, ContractsJson.Default.RefundReply));
    }
}
