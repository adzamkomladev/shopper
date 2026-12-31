using System.Diagnostics;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class PaymentRefundBrowserTests
{
    [Fact]
    public async Task Reconciliation_names_the_refund_and_original_payment_for_staff()
    {
        var playwright = Environment.GetEnvironmentVariable("SHOPPER_PLAYWRIGHT");
        Assert.SkipUnless(playwright is not null, "Set SHOPPER_PLAYWRIGHT to the repository Playwright executable.");
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await PaymentExceptionTests.SeedAsync(database, register.Scope.OrgId);
        await database.RunAsync(
            """
            UPDATE order_refund r SET reason=CASE o.inbox_cursor WHEN 9001 THEN 'short_pick' ELSE 'cancelled' END,
              provider_reference='REFUND-RECEIPT-' || o.inbox_cursor
            FROM order_payment p JOIN online_order o ON o.id=p.order_id
            WHERE r.order_payment_id=p.id AND o.inbox_cursor IN (9001,9002);
            UPDATE order_payment p SET provider_reference='PAYMENT-RECEIPT-' || o.inbox_cursor
            FROM online_order o WHERE o.id=p.order_id AND o.inbox_cursor IN (9001,9002);
            """
        );
        await using var box = await Box.StartAsync(database);
        var directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../browser"));
        var start = new ProcessStartInfo(
            playwright,
            ["test", "-c", directory, "management/paymentrefund.spec.ts", "--workers=1", "--reporter=list"]
        )
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["SHOPPER_WEB_URL"] = box.Address.ToString();
        start.Environment["SHOPPER_REFUND_ID"] = await database.OneAsync(
            "SELECT r.id FROM order_refund r JOIN order_payment p ON p.id=r.order_payment_id JOIN online_order o ON o.id=p.order_id WHERE o.inbox_cursor=9001"
        );
        start.Environment["SHOPPER_PAYMENT_ID"] = await database.OneAsync(
            "SELECT p.id FROM order_payment p JOIN online_order o ON o.id=p.order_id WHERE o.inbox_cursor=9001"
        );
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));
    }
}
