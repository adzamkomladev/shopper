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
public sealed class RefundTests : RefundShop
{
    [Fact]
    public async Task Refunds_leave_the_rows_v1_left_and_a_repeat_changes_nothing()
    {
        var payments = new AccountPayments(Shop.Commands);
        var upload = Accounts.Element(Accounts.Data["payment"]).Deserialize(ContractsJson.Default.AccountPaymentUpload)!;
        await payments.AcceptAsync(Accounts.Register, upload.Payment, upload.Proof, "test", default);
        foreach (var refund in Accounts.Refunds.Select(RefundEvents.Decode))
            await AcceptAsync(refund);
        Assert.Equal("CONFLICT", await RefusalAsync(Recorded(0) with { Refund = Recorded(0).Refund with { Reason = "Other" } }));
        var audits = await Database.OneAsync("SELECT count(*) FROM audit_log");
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
            Assert.Equal(Accounts.Expected(name), await Accounts.ActualAsync(Database, name));
        Assert.Equal(audits, await Database.OneAsync("SELECT count(*) FROM audit_log"));
        Assert.Single(Shop.Outbox.Jobs.OfType<MomoRefundMoved>());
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

    [Theory]
    [InlineData("more than was sold", "REFUND_EXCEEDS_SALE")]
    [InlineData("a final sale", "FINAL_SALE")]
    [InlineData("cash for a sale on account", "INVALID_TOTALS")]
    [InlineData("a bigger payout", "INVALID_TOTALS")]
    [InlineData("a payout in odd pesewas", "INVALID_TOTALS")]
    [InlineData("more credit than was ever charged", "INVALID_TOTALS")]
    [InlineData("before the cashier signed in", "INVALID_SESSION")]
    [InlineData("another shop's register", "SCOPE")]
    [InlineData("an approver who may not", "INVALID_SESSION")]
    [InlineData("an unknown sale", "INVALID_REFERENCE")]
    [InlineData("changed tax", "INVALID_REFERENCE")]
    public async Task A_refund_that_does_not_add_up_is_refused(string how, string code)
    {
        var recorded = Recorded(0);
        var (refund, line) = (recorded.Refund, recorded.Refund.Lines[0]);
        if (how == "a final sale")
            await Database.RunAsync($"UPDATE product SET final_sale = true WHERE id = '{line.ProductId}'");
        var changed = how switch
        {
            "more than was sold" => refund with
            {
                Lines = [line with { Tax = line.Tax with { QuantityThousandths = 9_000_000 } }],
            },
            "cash for a sale on account" => refund with { AccountCredit = 0, Total = refund.Totals.Gross },
            "a payout in odd pesewas" => refund with { Total = refund.Total + 300, CashRounding = 300 },
            "more credit than was ever charged" => refund with
            {
                AccountCredit = 250_000,
                Total = refund.Totals.Gross - 250_000 + refund.CashRounding,
            },
            "before the cashier signed in" => refund with { DeviceTime = refund.DeviceTime.AddYears(-1) },
            "a bigger payout" => refund with { Total = refund.Total + 1_000 },
            "another shop's register" => refund with { DeviceId = Guid.CreateVersion7() },
            "an approver who may not" => refund with { ApproverId = Guid.CreateVersion7() },
            "an unknown sale" => refund with { OriginalSaleId = Guid.CreateVersion7() },
            "changed tax" => refund with { Lines = [line with { Tax = line.Tax with { Vat = line.Tax.Vat + 1 } }] },
            _ => refund,
        };

        Assert.Equal(code, await RefusalAsync(recorded with { Refund = changed }));
        Assert.Equal("0", await Database.OneAsync("SELECT count(*) FROM refund"));
    }
}
