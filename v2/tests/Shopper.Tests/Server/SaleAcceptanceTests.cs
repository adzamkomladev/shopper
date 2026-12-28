using System.Text.Json.Nodes;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

public sealed class SaleAcceptanceTests
{
    private const string Journal = """
        SELECT concat_ws('|', e.source_id, e.posted_on, e.memo, a.system_key, l.amount) FROM journal_line l
        JOIN journal_entry e ON e.id = l.entry_id JOIN ledger_account a ON a.id = l.account_id ORDER BY 1
        """;
    private const string Stock = """
        SELECT concat_ws('|', sale_id, sale_line_id, product_id, reason, quantity_thousandths, occurred_at) FROM stock_movement
        WHERE sale_id IS NOT NULL ORDER BY 1
        """;
    private const string Sales = """
        SELECT concat_ws('|', id, content_hash, receipt_number, total, paid, change, cash_rounding, occurred_at, receipt, payload)
        FROM sale ORDER BY 1
        """;
    private const string Fiscal =
        "SELECT concat_ws('|', sale_id, kind, invoice_number, status, payload) FROM fiscal_doc ORDER BY 1";
    private const string Tenders =
        "SELECT concat_ws('|', sale_id, position, id, kind, amount, payment_id) FROM sale_tender ORDER BY 1";

    /// <summary>T02 at the server: v2 records the golden day exactly as v1's own server did.</summary>
    [Fact]
    public async Task The_golden_day_leaves_the_same_books_stock_and_receipts_as_v1()
    {
        await using var v1 = await Database.CreateAsync();
        await using var v2 = await Database.BeforeTradingAsync();
        var shop = new Shop(v2);
        foreach (var sale in Golden.Uploaded)
            await shop.AcceptAsync(sale);

        foreach (var records in new[] { Sales, Tenders, Journal, Stock, Fiscal })
            Assert.Equal(await v1.RowsAsync(records), await v2.RowsAsync(records));
        Assert.Equal(["0"], await v2.RowsAsync("SELECT sum(amount) FROM journal_line"));
        await AssertChainAsync(v2);
    }

    /// <summary>The server half of T05: a lost answer means the same sale arrives again, and nothing doubles.</summary>
    [Fact]
    public async Task A_sale_sent_again_answers_the_same_and_changes_nothing()
    {
        await using var database = await Database.BeforeTradingAsync();
        var shop = new Shop(database);
        var sale = SaleEvents.Decode(Golden.Sales[0].Event);

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => shop.AcceptAsync(sale)));

        Assert.Single(answers.Distinct());
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM sale"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM journal_entry"));
        Assert.Equal("-1000", await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
        Assert.Single(shop.Outbox.Changes);
    }

    [Fact]
    public async Task Sales_v1_already_accepted_are_recognised_after_the_upgrade()
    {
        await using var database = await Database.CreateAsync();
        var books = await database.RowsAsync(Journal);
        foreach (var sale in Golden.Uploaded)
            Assert.Equal(
                await database.OneAsync($"SELECT store_sequence FROM sale WHERE id = '{sale.Sale.Id}'"),
                (await new Shop(database).AcceptAsync(sale)).Sequence
            );
        Assert.Equal(books, await database.RowsAsync(Journal));
    }

    [Theory]
    [InlineData("a changed price", "INVALID_REFERENCE")]
    [InlineData("tax taken off", "INVALID_TOTALS")]
    [InlineData("a smaller total", "INVALID_TOTALS")]
    [InlineData("short payment", "INVALID_TOTALS")]
    [InlineData("a number from no block", "INVALID_EVENT")]
    [InlineData("another register's number", "SCOPE")]
    [InlineData("a payment nobody made", "INVALID_PAYMENT")]
    public async Task A_sale_that_does_not_add_up_is_refused_and_leaves_nothing(string tampering, string code)
    {
        await using var database = await Database.BeforeTradingAsync();
        var good = SaleEvents.Decode(Golden.Sales.Single(s => s.Name == "cash with change").Event);
        var (sale, line) = (good.Sale, good.Sale.Lines[0]);
        var bad = tampering switch
        {
            "a changed price" => sale with { Lines = [line with { Tax = line.Tax with { UnitPrice = 60_000 } }] },
            "tax taken off" => sale with { Lines = [line with { Tax = line.Tax with { Vat = 0 } }] },
            "a smaller total" => sale with { Totals = sale.Totals with { Gross = 100_000 } },
            "short payment" => sale with { Tenders = [sale.Tenders[0] with { Amount = 110_000 }], Paid = 110_000 },
            "a number from no block" => sale with { ReceiptNumber = "BR01-T01-099999" },
            "another register's number" => sale with { ReceiptNumber = "BR01-T02-000001" },
            _ => sale with { Tenders = [new SaleTender(Guid.NewGuid(), "momo", 120_000, "made-up")], Paid = 120_000, Change = 0 },
        };

        var refused = await Assert.ThrowsAsync<RuleException>(() => new Shop(database).AcceptAsync(good with { Sale = bad }));

        Assert.Equal(code, refused.Code);
        Assert.Equal("0", await database.OneAsync("SELECT (SELECT count(*) FROM sale) + (SELECT count(*) FROM journal_entry)"));
    }

    /// <summary>Every row names the hash of the row before it, across v1's rows and v2's.</summary>
    internal static async Task AssertChainAsync(Database database)
    {
        var rows = (
            await database.RowsAsync(
                $"SELECT json_build_array(chain_seq, prev_hash, hash)::text FROM audit_log WHERE org_id = '{Golden.Id("orgId")}' ORDER BY chain_seq"
            )
        )
            .Select(r => JsonNode.Parse(r)!.AsArray())
            .ToList();
        var previous = AuditEntry.Genesis;
        foreach (var (index, row) in rows.Index())
        {
            Assert.Equal(index + 1, row[0]!.GetValue<long>());
            Assert.Equal(previous, row[1]!.GetValue<string>());
            previous = row[2]!.GetValue<string>();
        }
    }
}
