using System.Net;
using System.Security.Cryptography;
using System.Text;
using Shopper.Application.Checkout;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ReceiptFileTests
{
    [Fact]
    public async Task Cash_offline_keeps_a_pdf_in_the_encrypted_profile_even_when_there_is_no_object_store()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var cashier = await till.ReadyAsync();
        await box.KillAsync();
        var sale = (await till.SellAsync(cashier, WebCounter.Milo, 700_000)).Receipt!;
        var bytes = Convert.FromHexString(await till.OneAsync("SELECT hex(pdf) FROM receipt_output"));
        CheckPdf(bytes, sale.Header.ReceiptNumber!);
        var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Assert.Equal(digest, await till.OneAsync("SELECT pdf_sha256 FROM receipt_output"));
        await till.RestartAsync();
        await box.StartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM sale"));
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM asset WHERE purpose = 'sale_receipt'"));
        Assert.Equal(
            "1",
            await till.OneAsync("SELECT count(*) FROM receipt_output WHERE uploaded_at IS NULL AND upload_attempts > 0")
        );
        Assert.Equal(bytes, Convert.FromHexString(await till.OneAsync("SELECT hex(pdf) FROM receipt_output")));
    }

    [Fact]
    public async Task Browser_download_requires_permission_and_returns_the_original_pdf_across_restarts()
    {
        await using var db = await Database.EmptyAsync();
        var register = await WebCounter.OpenAsync(db);
        await register.ScanAsync(WebCounter.Milo);
        var sale = await register.PayAsync(new Payment("cash", 700_000));
        Assert.NotNull(sale);
        var path = $"/sales/{sale}/receipt.pdf";
        await using var box = await Box.StartAsync(db);
        Assert.NotEqual(HttpStatusCode.OK, (await box.Http.GetAsync(path)).StatusCode);
        using var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "efua@makola.test", password = "makola-cashier" });
        var number = await db.OneAsync("SELECT receipt_number FROM sale");
        var first = await browser.ReadAsync(path);
        CheckPdf(Encoding.ASCII.GetBytes(first), number);
        var digest = await db.OneAsync("SELECT sha256 FROM browser_receipt");
        Assert.Equal(digest, Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(first))));
        await box.KillAsync();
        await box.StartAsync();
        Assert.Equal(first, await browser.ReadAsync(path));
        await box.KillAsync();
        using var sdc = new FakeSdc();
        box.Sdc = sdc.Address;
        await box.StartAsync();
        await Until.TrueAsync(async () => await db.OneAsync("SELECT status FROM fiscal_doc") == "accepted", () => box.Log);
        var signed = await browser.ReadAsync(path);
        Assert.Contains("SDC-TEST-01", signed);
        Assert.Contains("SIG1", signed);
        Assert.Contains("/ASCIIHexDecode", signed);
        var page = await browser.ReadAsync($"/sales/{sale}");
        Assert.Contains("SDC-TEST-01", page);
        Assert.Contains(@"data:image\u002Fpng;base64,", page);
        Assert.Equal(signed, await browser.ReadAsync(path));
        await db.RevokeAsync("sale.create");
        Assert.NotEqual(HttpStatusCode.OK, await browser.StatusAsync(path));
    }

    private static void CheckPdf(byte[] bytes, string number)
    {
        var document = Encoding.ASCII.GetString(bytes);
        Assert.StartsWith("%PDF-", document);
        Assert.EndsWith("%%EOF", document.TrimEnd());
        var table = int.Parse(document.Split("startxref\n").Last().Split('\n')[0]);
        Assert.StartsWith("xref", document[table..]);
        Assert.Contains(number, document);
        Assert.Contains("Milo tin 400 g", document);
        Assert.Contains("TOTAL", document);
    }
}
