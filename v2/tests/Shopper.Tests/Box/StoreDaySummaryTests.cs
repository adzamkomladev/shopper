using Shopper.Application.Checkout;
using Shopper.Application.Payments;
using Shopper.Application.Reports;
using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class StoreDaySummaryTests
{
    [Fact]
    public async Task Closing_a_day_keeps_its_summary_and_records_it_once_across_restart()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2);
        var store = register.Scope.StoreId;
        await using var box = await Box.StartAsync(database);
        using var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        Assert.Equal("""{"started":true}""", await browser.PostAsync("/reports/days/start", new { storeId = store, day }));
        await Until.TrueAsync(
            async () =>
                await database.OneAsync($"SELECT status FROM store_day WHERE store_id='{store}' AND day='{day:yyyy-MM-dd}'")
                == "closed",
            () => box.Log
        );

        Assert.Equal(
            "0|0|0|0",
            await database.OneAsync(
                $"SELECT concat_ws('|',summary->>'journal',summary->>'zTotal',summary->>'difference',jsonb_array_length(summary->'missing')) FROM store_day WHERE store_id='{store}' AND day='{day:yyyy-MM-dd}'"
            )
        );
        Assert.Equal(
            "1",
            await database.OneAsync(
                $"SELECT count(*) FROM audit_log WHERE command='store-day.summary' AND payload->>'day'='{day:yyyy-MM-dd}' AND payload->>'storeId'='{store}'"
            )
        );
        await box.KillAsync();
        await box.StartAsync();
        Assert.Equal(
            "1",
            await database.OneAsync(
                $"SELECT count(*) FROM audit_log WHERE command='store-day.summary' AND payload->>'day'='{day:yyyy-MM-dd}' AND payload->>'storeId'='{store}'"
            )
        );
    }

    [Fact]
    public async Task A_sale_after_the_last_z_is_visible_as_a_difference_and_missing_register()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        var register = counter.Cashier.Register;
        await counter.Shifts.OpenAsync(counter.Cashier, 0, default);
        await counter.ScanAsync(WebCounter.Milo);
        await counter.PayAsync(new Payment("cash", 700_000));
        var shift = (await counter.ShiftAsync())!;
        Assert.NotNull(await counter.Closing.CountAsync(counter.Cashier, shift.Id, WebCounter.Counted(689_000), default));
        await counter.Shifts.OpenAsync(counter.Cashier, 0, default);
        await counter.ScanAsync(WebCounter.Milo);
        await counter.PayAsync(new Payment("cash", 700_000));

        var day = Accra.Day(DateTimeOffset.UtcNow);
        var key = StoreDays.Key(register.OrgId, register.StoreId, day);
        await database.RunAsync(
            $"""
            INSERT INTO workflow_run(org_id,instance_id,business_key,type,current_step,status,engine)
            VALUES ('{register.OrgId}','{key}','{key}','store-day','open','waiting','runwick');
            UPDATE store_day SET status='open' WHERE org_id='{register.OrgId}' AND store_id='{register.StoreId}' AND day='{day:yyyy-MM-dd}';
            """
        );
        var shop = new Shop(database);
        using var provider = new Paystack(new PaystackSettings(null, null, PaystackSettings.Live));
        var days = new StoreDays(shop.Commands, provider);
        var context = new CommandContext(register.OrgId, "test");
        await days.StepAsync(context, register.StoreId, day, "reminder", default);
        await days.StepAsync(context, register.StoreId, day, "close", default);
        Assert.Equal(
            $"1378000|689000|689000|{register.DeviceId}",
            await database.OneAsync(
                $"SELECT concat_ws('|',summary->>'journal',summary->>'zTotal',summary->>'difference',summary->'missing'->>0) FROM store_day WHERE org_id='{register.OrgId}' AND store_id='{register.StoreId}' AND day='{day:yyyy-MM-dd}'"
            )
        );
        Assert.Contains(
            register.DeviceId.ToString(),
            await database.OneAsync("SELECT payload::text FROM audit_log WHERE command='store-day.reminder'")
        );
    }
}
