using System.Text.Json;
using Shopper.Application.Customers;
using Shopper.Application.Refunds;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>Refunds of the sales v1 recorded, checked row by row against what v1 wrote for the same events.</summary>
public sealed class RefundTests : IAsyncLifetime
{
    private Database _database = null!;
    private Shop _shop = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await Database.CreateAsync(Accounts.Dump);
        _shop = new Shop(_database);
        // The recording's credit notes come from the till's next block of numbers.
        await _database.RunAsync(
            $"INSERT INTO receipt_block (org_id, device_id, start, \"end\") VALUES ('{Accounts.Register.OrgId}', '{Accounts.Register.DeviceId}', 101, 200)"
        );
        foreach (var sale in Accounts.Sales)
            await _shop.AcceptAsync(sale, Accounts.Register, Accounts.Proof);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private Task<AcceptedRefund> AcceptAsync(RefundEvent refund) =>
        new RefundAcceptance(_shop.Commands).AcceptAsync(Accounts.Register, refund, Accounts.Proof, default);

    private async Task<string> RefusalAsync(RefundEvent refund) =>
        (await Assert.ThrowsAsync<RuleException>(() => AcceptAsync(refund))).Code;

    private static RefundEvent Recorded(int index) => RefundEvents.Decode(Accounts.Refunds.ElementAt(index));

    [Fact]
    public async Task Refunds_leave_the_rows_v1_left_and_a_repeat_changes_nothing()
    {
        var payments = new AccountPayments(_shop.Commands);
        var upload = Accounts.Element(Accounts.Data["payment"]).Deserialize(ContractsJson.Default.AccountPaymentUpload)!;
        await payments.AcceptAsync(Accounts.Register, upload.Payment, upload.Proof, "test", default);
        foreach (var refund in Accounts.Refunds.Select(RefundEvents.Decode))
            await AcceptAsync(refund);
        Assert.Equal("CONFLICT", await RefusalAsync(Recorded(0) with { Refund = Recorded(0).Refund with { Reason = "Other" } }));
        var audits = await _database.OneAsync("SELECT count(*) FROM audit_log");
        foreach (var (index, refund) in Accounts.Refunds.Select(RefundEvents.Decode).Index())
        {
            var again = await AcceptAsync(refund);
            var expected = Accounts.Data["refunds"]![index]!["accepted"]!;
            Assert.Equal(
                ((string)expected["id"]!, (string)expected["occurredAt"]!, (long)expected["total"]!),
                (again.Id.ToString(), IsoTime.Format(again.OccurredAt), again.Total)
            );
        }

        foreach (var name in Accounts.Data["rows"]!.AsObject().Select(r => r.Key))
            Assert.Equal(Accounts.Expected(name), await Accounts.ActualAsync(_database, name));
        Assert.Equal(audits, await _database.OneAsync("SELECT count(*) FROM audit_log"));
        Assert.Single(_shop.Outbox.Jobs.OfType<MomoRefundMoved>());
    }

    [Fact]
    public async Task A_till_that_builds_the_same_refund_builds_the_same_event()
    {
        foreach (var recorded in Accounts.Refunds.Select(RefundEvents.Decode))
        {
            var refund = recorded.Refund;
            var sold = await SoldAsync(refund.OriginalSaleId);
            var stamp = new RefundStamp(
                refund.Id,
                refund.OrgId,
                refund.DeviceId,
                refund.StoreId,
                refund.BranchId,
                refund.CashierId,
                refund.SessionId,
                refund.AppVersion,
                refund.DeviceTime,
                refund.ClockOffsetMs,
                refund.CreditNoteNumber
            );
            var returned = refund.Lines.Select(l => new ReturnedLine(l.OriginalLineId, l.Tax.QuantityThousandths)).ToList();

            var built = RefundBuilder.Build(
                sold,
                returned,
                refund.Tender,
                refund.Reason,
                refund.ApproverId,
                stamp,
                Settlement.RoundToTenPesewas
            );

            // Line ids are new each time; everything else, the money above all, is v1's to the last unit.
            var lines = built.Refund.Lines.Zip(refund.Lines, (mine, theirs) => mine with { Id = theirs.Id }).ToList();
            Assert.Equal(RefundEvents.ContentHash(refund), RefundEvents.ContentHash(built.Refund with { Lines = lines }));
            await AcceptAsync(recorded);
        }
    }

    /// <summary>1.25 returned in two halves pays 0.60, then 0.70. v1 refused the second as rounded by too much.</summary>
    [Fact]
    public async Task The_second_half_of_a_cash_refund_may_round_by_more_than_five_pesewas()
    {
        var sale = Accounts.Sales.Single(s => s.Sale.Totals.Gross == 12_500).Sale;
        var paid = new List<long>();
        for (var half = 0; half < 2; half++)
        {
            var refund = Build(await SoldAsync(sale.Id), sale.Lines[0].Id, 500);
            await AcceptAsync(refund);
            paid.Add(refund.Refund.Total);
        }

        Assert.Equal([6_000, 7_000], paid);
        Assert.Equal(sale.Total, paid.Sum());
        var sold = await SoldAsync(sale.Id);
        Assert.False(sold.Returnable(sale.Lines[0]));
        Assert.Equal((12_500, 0), (sold.CashRefunded, sold.Left(sale.Lines[0])));
    }

    [Theory]
    [InlineData("more than was sold", "REFUND_EXCEEDS_SALE")]
    [InlineData("a final sale", "FINAL_SALE")]
    [InlineData("cash for a sale on account", "INVALID_TOTALS")]
    [InlineData("a bigger payout", "INVALID_TOTALS")]
    [InlineData("another shop's register", "SCOPE")]
    [InlineData("an approver who may not", "INVALID_SESSION")]
    [InlineData("an unknown sale", "INVALID_REFERENCE")]
    [InlineData("changed tax", "INVALID_REFERENCE")]
    public async Task A_refund_that_does_not_add_up_is_refused(string how, string code)
    {
        var recorded = Recorded(0);
        var (refund, line) = (recorded.Refund, recorded.Refund.Lines[0]);
        if (how == "a final sale")
            await _database.RunAsync($"UPDATE product SET final_sale = true WHERE id = '{line.ProductId}'");
        var changed = how switch
        {
            "more than was sold" => refund with
            {
                Lines = [line with { Tax = line.Tax with { QuantityThousandths = 9_000_000 } }],
            },
            "cash for a sale on account" => refund with { AccountCredit = 0, Total = refund.Totals.Gross },
            "a bigger payout" => refund with { Total = refund.Total + 1_000 },
            "another shop's register" => refund with { DeviceId = Guid.CreateVersion7() },
            "an approver who may not" => refund with { ApproverId = Guid.CreateVersion7() },
            "an unknown sale" => refund with { OriginalSaleId = Guid.CreateVersion7() },
            "changed tax" => refund with { Lines = [line with { Tax = line.Tax with { Vat = line.Tax.Vat + 1 } }] },
            _ => refund,
        };

        Assert.Equal(code, await RefusalAsync(recorded with { Refund = changed }));
        Assert.Equal("0", await _database.OneAsync("SELECT count(*) FROM refund"));
    }

    private async Task<SoldSale> SoldAsync(Guid saleId)
    {
        await using var db = await _database.Source.OpenConnectionAsync();
        return (await RefundLookup.ByIdAsync(db, Accounts.Register.OrgId, Accounts.Register.StoreId, saleId, default))!;
    }

    private static RefundEvent Build(SoldSale sold, Guid lineId, long quantity)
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
        return RefundBuilder.Build(
            sold,
            [new(lineId, quantity)],
            new RefundTender(TenderKinds.Cash),
            "Spoiled",
            null,
            stamp,
            Settlement.RoundToTenPesewas
        );
    }
}
