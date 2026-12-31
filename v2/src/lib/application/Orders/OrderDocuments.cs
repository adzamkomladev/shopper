using System.Text.Json;
using Shopper.Application.Sales;
using Shopper.Domain;
using Shopper.Domain.Catalogue;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

/// <summary>Reports and fiscal documents use the same tax snapshots. The original invoice remains intact.</summary>
internal sealed record OrderDocuments(
    Guid Order,
    Guid Store,
    Guid Branch,
    string Tender,
    DateTimeOffset At,
    ReceiptDocument Original
)
{
    internal async Task RecordAsync(
        CommandScope scope,
        OrderItem[] items,
        string suffix,
        Guid sourceId,
        bool fiscal,
        CancellationToken ct
    )
    {
        var adjustment = suffix != "C";
        var sale = suffix == "S";
        foreach (var item in items)
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO order_report_line(org_id,order_id,store_id,branch_id,source,kind,product_id,tender,tax,occurred_at)
                VALUES ({scope.OrgId},{Order},{Store},{Branch},{(adjustment ? "adjustment" : "refund")},
                  {(sale ? "sale" : "refund")},{item.ProductId},{Tender},{JsonSerializer.SerializeToNode(
                    item.Tax,
                    DomainJson.Default.TaxSnapshot
                )},{At})
                """,
                ct
            );
        if (!fiscal)
            return;
        var totals = SaleTotals.Of(items.Select(i => i.Tax));
        var header = Original.Header;
        var document = Original with
        {
            Header = header with
            {
                ReceiptNumber = $"{header.ReceiptNumber}-{suffix}",
                UtcTime = At,
                AccraTime = Accra.Clock(At),
            },
            Kind = sale ? "sale" : "refund",
            RefundOf = sale ? null : header.ReceiptNumber,
            Lines =
            [
                .. items.Select(i => new ReceiptLine(
                    i.Name,
                    i.Tax.QuantityThousandths,
                    i.Unit,
                    i.Tax.UnitPrice,
                    i.Tax.Discount,
                    i.Tax.Gross,
                    i.Tax.Base,
                    i.Tax.TaxClass
                )),
            ],
            TaxSummary = new ReceiptTax(
                totals.Base,
                totals.Nhil,
                totals.Getfund,
                totals.Covid,
                totals.Vat,
                Money.Sum(items.Where(i => i.Tax.TaxClass == TaxClasses.ZeroRated).Select(i => i.Tax.Base)),
                Money.Sum(items.Where(i => i.Tax.TaxClass == TaxClasses.Exempt).Select(i => i.Tax.Base))
            ),
            Gross = totals.Gross,
            CashRounding = 0,
            Total = totals.Gross,
            Subtotal = totals.Gross,
            Paid = sale ? totals.Gross : 0,
            Tenders = [.. Original.Tenders.Select(t => t with { Amount = totals.Gross })],
            Fiscal = null,
        };
        await DocumentRecords.FiscalAsync(
            scope,
            document,
            Store,
            Branch,
            (null, null),
            ct,
            orderRefundId: adjustment ? null : sourceId,
            adjustmentId: adjustment ? sourceId : null
        );
    }
}
