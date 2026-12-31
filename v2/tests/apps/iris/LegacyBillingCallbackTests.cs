using NSec.Cryptography;
using Shopper.Application.Billing;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class LegacyBillingCallbackTests
{
    [Fact]
    public async Task Legacy_invoice_callback_is_applied_once_without_claiming_its_original_workflow()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var org = register.Scope.OrgId;
        var invoice = Guid.CreateVersion7();
        var period = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-1);
        var key = $"billing-{org}-{period:yyyy-MM-dd}";
        await database.RunAsync(
            $"""
            INSERT INTO subscription(org_id,billing_day,next_invoice_on,status) VALUES ('{org}',1,current_date + 1,'read_only');
            INSERT INTO invoice(id,org_id,reference,period_start,period_end,stores,terminals,vat,amount,status)
            VALUES ('{invoice}','{org}','{invoice}','{period:yyyy-MM-dd}','{period.AddMonths(
                1
            ):yyyy-MM-dd}',1,1,100000,600000,'open');
            INSERT INTO workflow_run(org_id,instance_id,business_key,type,current_step,status)
            VALUES ('{org}','{key}','{key}','billing','reminder','waiting');
            """
        );
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(database, provider.Address);
        await HostedCheckout.NotifyAsync(box, invoice.ToString(), 10);
        Assert.Equal("open", await database.OneAsync($"SELECT status FROM invoice WHERE id='{invoice}'"));
        await HostedCheckout.NotifyAsync(box, invoice.ToString(), 6000);
        await HostedCheckout.NotifyAsync(box, invoice.ToString(), 6000);
        Assert.Equal("paid", await database.OneAsync($"SELECT status FROM invoice WHERE id='{invoice}'"));
        Assert.Equal("active", await database.OneAsync($"SELECT status FROM subscription WHERE org_id='{org}'"));
        Assert.Equal("1", await database.OneAsync($"SELECT count(*) FROM payment_event WHERE reference='{invoice}'"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command='billing.invoice.paid'"));
        Assert.Equal(
            "v1|reminder|waiting",
            await database.OneAsync(
                $"SELECT concat_ws('|',coalesce(engine,'v1'),current_step,status) FROM workflow_run WHERE instance_id='{key}'"
            )
        );
    }

    [Fact]
    public async Task Legacy_renewal_callback_extends_the_purchased_term_once_and_leaves_v1_owner()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var org = register.Scope.OrgId;
        var licence = Guid.CreateVersion7();
        var renewal = Guid.CreateVersion7();
        var until = new DateOnly(2027, 1, 15);
        var key = $"renewal-{licence}-{until:yyyy-MM-dd}";
        using var signing = new Key(
            SignatureAlgorithm.Ed25519,
            new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport }
        );
        using var issuer = new LicenceIssuer(
            System.Text.Json.JsonSerializer.Serialize(
                new
                {
                    kty = "OKP",
                    crv = "Ed25519",
                    d = System.Buffers.Text.Base64Url.EncodeToString(signing.Export(KeyBlobFormat.RawPrivateKey)),
                    x = System.Buffers.Text.Base64Url.EncodeToString(signing.PublicKey.Export(KeyBlobFormat.RawPublicKey)),
                }
            )
        );
        var signed = issuer
            .Issue(
                org,
                licence,
                "Makola",
                new(new string('a', 64), new string('A', 43)),
                5,
                until.ToString("yyyy-MM-dd"),
                DateTimeOffset.UtcNow
            )
            .ToJsonString();
        await database.RunAsync(
            $"""
            INSERT INTO licence_purchase(org_id,reference,amount,terminals,maintenance_months,checkout_url,licence_id,status,paid_at,licence)
            VALUES ('{org}','original',312000000,5,12,'paid','{licence}','paid',now(),'{signed}');
            INSERT INTO licence_purchase(id,org_id,kind,reference,amount,vat,terminals,maintenance_months,checkout_url,renews_licence_id,renews_until)
            VALUES ('{renewal}','{org}','renewal','{renewal}',72000000,12000000,5,12,'checkout','{licence}','{until:yyyy-MM-dd}');
            INSERT INTO workflow_run(org_id,instance_id,business_key,type,current_step,status)
            VALUES ('{org}','{key}','{key}','renewal','remind-30','waiting');
            """
        );
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(database, provider.Address);
        LicenceTests.SetKey(box, signing);
        await box.KillAsync();
        await box.StartAsync();
        await HostedCheckout.NotifyAsync(box, renewal.ToString(), 720000);
        await HostedCheckout.NotifyAsync(box, renewal.ToString(), 720000);
        Assert.Equal("paid", await database.OneAsync($"SELECT status FROM licence_purchase WHERE id='{renewal}'"));
        Assert.Equal(
            "2028-01-15",
            await database.OneAsync($"SELECT licence->>'maintenanceUntil' FROM licence_purchase WHERE licence_id='{licence}'")
        );
        Assert.Equal("1", await database.OneAsync($"SELECT count(*) FROM payment_event WHERE reference='{renewal}'"));
        Assert.Equal(
            "1",
            await database.OneAsync($"SELECT count(*) FROM journal_entry WHERE source='licence' AND source_id='{renewal}'")
        );
        Assert.Equal(
            "0",
            await database.OneAsync(
                $"SELECT sum(l.amount) FROM journal_line l JOIN journal_entry e ON e.id=l.entry_id WHERE e.source_id='{renewal}'"
            )
        );
        Assert.Equal(
            "v1|remind-30|waiting",
            await database.OneAsync(
                $"SELECT concat_ws('|',coalesce(engine,'v1'),current_step,status) FROM workflow_run WHERE instance_id='{key}'"
            )
        );
    }

    [Fact]
    public async Task Paying_one_legacy_invoice_keeps_the_shop_read_only_if_another_is_overdue()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var invoice = Guid.CreateVersion7();
        var org = register.Scope.OrgId;
        await database.RunAsync(
            $"""
            INSERT INTO subscription(org_id,billing_day,next_invoice_on,status) VALUES ('{org}',1,current_date+1,'read_only');
            INSERT INTO invoice(id,org_id,reference,period_start,period_end,stores,terminals,vat,amount,status)
            VALUES ('{invoice}','{org}','{invoice}',current_date-60,current_date-30,1,1,100000,600000,'open'),
              (uuidv7(),'{org}','another',current_date-30,current_date,1,1,100000,600000,'open');
            """
        );
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(database, provider.Address);
        await HostedCheckout.NotifyAsync(box, invoice.ToString(), 6000);
        Assert.Equal("paid", await database.OneAsync($"SELECT status FROM invoice WHERE id='{invoice}'"));
        Assert.Equal("read_only", await database.OneAsync($"SELECT status FROM subscription WHERE org_id='{org}'"));
    }
}
