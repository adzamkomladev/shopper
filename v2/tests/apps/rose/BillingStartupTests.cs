using NSec.Cryptography;
using Shopper.Application.Billing;
using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class BillingStartupTests
{
    [Fact]
    public async Task Existing_subscription_issues_one_invoice_one_checkout_and_one_email_across_restart()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        using var provider = new FakePaystack();
        using var mail = new FakePaystack();
        HostedCheckout.Initialize(provider);
        await using var box = await Box.StartAsync(database, provider.Address);
        await SignupTests.EnableAsync(box, mail);
        await database.RunAsync(
            $"INSERT INTO subscription(org_id,billing_day,next_invoice_on) VALUES ('{register.Scope.OrgId}',least(28,extract(day from current_date)::int),current_date)"
        );
        await box.KillAsync();
        await box.StartAsync();
        await Until.TrueAsync(
            async () => await database.OneAsync("SELECT count(*) FROM invoice WHERE checkout_url IS NOT NULL") == "1",
            () => box.Log,
            60
        );
        await Until.TrueAsync(() => Task.FromResult(mail.Asked.Any(a => a.Path == "/emails")), () => box.Log, 60);
        var invoice = await database.OneAsync("SELECT id FROM invoice");
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        var desk = await client.DeskAsync("billing", "", "", 0, owner.Token);
        var row = Assert.Single(desk.Rows, item => item.Id == invoice);
        var pay = Assert.Single(row.Actions, action => action.Key == "pay");
        var values = pay.Fields.ToDictionary(field => field.Key, field => field.Value);
        Assert.Equal(
            "https://checkout.paystack.com/test",
            (
                await client.SubmitAsync(
                    new DeskEdit("billing", "pay", Guid.CreateVersion7(), row.Id, row.Version, values),
                    owner.Token
                )
            ).Url
        );
        await box.KillAsync();
        await box.StartAsync();
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM invoice"));
        Assert.Equal("2", await database.OneAsync("SELECT count(*) FROM workflow_run WHERE type='billing' AND engine='runwick'"));
        Assert.Single(provider.Asked, call => call.Path == "/transaction/initialize");
        Assert.Single(mail.Asked, call => call.Path == "/emails");
    }

    [Fact]
    public async Task Restored_box_does_not_resume_a_cloud_subscription()
    {
        await using var source = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(source);
        await source.RunAsync(
            $"INSERT INTO subscription(org_id,billing_day,next_invoice_on,status) VALUES ('{register.Scope.OrgId}',1,current_date,'active')"
        );
        await using var restored = await source.CloneAsync();
        using var provider = new FakePaystack();
        HostedCheckout.Initialize(provider);
        await using var box = await Box.StartAsync(restored, provider.Address);
        Assert.Equal("0", await restored.OneAsync("SELECT count(*) FROM workflow_run WHERE type='billing'"));
        Assert.Equal("0", await restored.OneAsync("SELECT count(*) FROM invoice"));
        Assert.Equal("active", await restored.OneAsync("SELECT status FROM subscription"));
        Assert.DoesNotContain(provider.Asked, call => call.Path == "/transaction/initialize");
    }

    [Fact]
    public async Task Restored_box_allows_price_changes_with_imported_read_only_subscription()
    {
        await using var source = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(source);
        await source.RunAsync(
            $"INSERT INTO subscription(org_id,billing_day,next_invoice_on,status) VALUES ('{register.Scope.OrgId}',1,current_date,'read_only')"
        );
        await using var restored = await source.CloneAsync();
        await using var box = await Box.StartAsync(restored);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("catalogue", "MILO-400", "", 0, owner.Token)).Rows);
        var action = Assert.Single(row.Actions, a => a.Key == "price");
        var fields = action.Fields.ToDictionary(field => field.Key, field => field.Value);
        fields["amount"] = "70.00";
        fields["reason"] = "New price";
        fields["start"] = "";
        await client.SubmitAsync(
            new DeskEdit("catalogue", "price", Guid.CreateVersion7(), row.Id, row.Version, fields),
            owner.Token
        );
        Assert.Equal(
            "700000",
            await restored.OneAsync(
                $"SELECT amount FROM price WHERE product_id='{row.Id}' ORDER BY valid_from DESC,id DESC LIMIT 1"
            )
        );
        Assert.Equal("read_only", await restored.OneAsync("SELECT status FROM subscription"));
    }

    [Fact]
    public async Task Existing_paid_licence_gets_one_renewal_checkout_and_one_email_across_restart()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var licence = Guid.CreateVersion7();
        var until = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(27);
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
                register.Scope.OrgId,
                licence,
                "Makola",
                new(new string('a', 64), new string('A', 43)),
                5,
                until.ToString("yyyy-MM-dd"),
                DateTimeOffset.UtcNow
            )
            .ToJsonString();
        using var provider = new FakePaystack();
        using var mail = new FakePaystack();
        HostedCheckout.Initialize(provider);
        await using var box = await Box.StartAsync(database, provider.Address);
        LicenceTests.SetKey(box, signing);
        await SignupTests.EnableAsync(box, mail);
        await database.RunAsync(
            $"""
            UPDATE org SET mode='relay' WHERE id='{register.Scope.OrgId}';
            INSERT INTO licence_purchase(org_id,reference,amount,terminals,maintenance_months,checkout_url,licence_id,status,paid_at,licence)
            VALUES ('{register.Scope.OrgId}','original',312000000,5,12,'paid','{licence}','paid',now(),'{signed}');
            """
        );
        await box.KillAsync();
        await box.StartAsync();
        await Until.TrueAsync(
            async () =>
                await database.OneAsync("SELECT count(*) FROM licence_purchase WHERE kind='renewal' AND checkout_url IS NOT NULL")
                == "1",
            () => box.Log,
            60
        );
        await Until.TrueAsync(() => Task.FromResult(mail.Asked.Any(a => a.Path == "/emails")), () => box.Log, 60);
        var renewal = await database.OneAsync("SELECT id FROM licence_purchase WHERE kind='renewal'");
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        var row = Assert.Single((await client.DeskAsync("billing", "", "", 0, owner.Token)).Rows, item => item.Id == renewal);
        var pay = Assert.Single(row.Actions, action => action.Key == "pay");
        Assert.Equal(
            "https://checkout.paystack.com/test",
            (
                await client.SubmitAsync(
                    new DeskEdit(
                        "billing",
                        "pay",
                        Guid.CreateVersion7(),
                        row.Id,
                        row.Version,
                        pay.Fields.ToDictionary(field => field.Key, field => field.Value)
                    ),
                    owner.Token
                )
            ).Url
        );
        await box.KillAsync();
        await box.StartAsync();
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM licence_purchase WHERE kind='renewal'"));
        Assert.Single(provider.Asked, call => call.Path == "/transaction/initialize");
        Assert.Single(mail.Asked, call => call.Path == "/emails");
    }
}
