using System.Buffers.Text;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NSec.Cryptography;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class LicenceTests
{
    [Fact]
    public async Task Purchase_requires_verified_payment_then_returns_one_machine_bound_v1_licence()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        using var provider = new FakePaystack();
        using var issuer = new Key(
            SignatureAlgorithm.Ed25519,
            new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport }
        );
        await using var box = await Box.StartAsync(database, provider.Address);
        SetKey(box, issuer);
        await SignupTests.EnableAsync(box, provider);
        using var guest = new Browser(box.Address);
        var link = (await SignupTests.StartAsync(guest, provider, box, SignupTests.Form)).Split("?token=");
        await guest.PostAsync(link[0], new { token = link[1], password = SignupTests.Password });
        await database.RunAsync("""UPDATE org SET name='Café "Ama" 🍞' WHERE slug='ansa'""");
        var request = new { request = Code("a") };
        await guest.PostAsync("/billing/licence/issue", request);
        Assert.Equal(HttpStatusCode.NotFound, await guest.StatusAsync("/billing/licence/download"));
        HostedCheckout.Initialize(provider);
        var options = new { years = 3, extraTerminals = 2 };
        var invoice = await guest.PostAsync("/billing/licence/purchases", options);
        Assert.Contains("checkout.paystack.com", invoice);
        await guest.PostAsync("/billing/licence/purchases", options);
        var init = Assert.Single(provider.Asked, a => a.Path == "/transaction/initialize").Body!;
        Assert.Equal(5_040_000L, (long)init["amount"]!);
        Assert.Equal(new Uri(box.Address, "/billing/licence").ToString(), (string?)init["callback_url"]);
        var id = (string)init["reference"]!;
        await HostedCheckout.NotifyAsync(box, id, 500);
        HostedCheckout.Verify(provider, id, 100);
        await guest.ReadAsync($"/billing/licence?reference={id}");
        Assert.Equal("open", await database.OneAsync("SELECT status FROM licence_purchase"));
        HostedCheckout.Verify(provider, id, 5_040_000);
        await guest.ReadAsync($"/billing/licence?reference={id}");
        await HostedCheckout.NotifyAsync(box, id, 5_040_000);
        Assert.Equal("paid", await database.OneAsync("SELECT status FROM licence_purchase"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM journal_entry WHERE source='licence'"));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        await guest.PostAsync("/billing/licence/issue", request);
        var file = await guest.ReadAsync("/billing/licence/download");
        var licence = JsonNode.Parse(file)!;
        Assert.Equal("lic/1", (string?)licence["format"]);
        Assert.Equal(7, (int)licence["terminals"]!);
        Assert.Equal(new string('a', 64), (string?)licence["machine"]);
        Assert.Equal("Café \"Ama\" 🍞", (string?)licence["site"]);
        // v1 JSON.stringify writes the Unicode text literally, even outside the basic multilingual plane.
        var message = Encoding.UTF8.GetBytes(
            $$"""["lic/1","{{licence["id"]}}","{{licence["org"]}}","Café \"Ama\" 🍞","{{licence["machine"]}}","{{licence["key"]}}",7,"{{licence["issuedAt"]}}","{{licence["maintenanceUntil"]}}"]"""
        );
        Assert.True(
            SignatureAlgorithm.Ed25519.Verify(issuer.PublicKey, message, Base64Url.DecodeFromChars((string)licence["signature"]!))
        );
        await guest.PostAsync("/billing/licence/issue", new { request = Code("b") });
        Assert.Equal(file, await guest.ReadAsync("/billing/licence/download"));
        using var other = new Browser(box.Address);
        await other.PostAsync(
            "/sign-in",
            new
            {
                shopCode = "makola",
                email = "ama@makola.test",
                password = "makola-owner",
            }
        );
        Assert.Equal(HttpStatusCode.NotFound, await other.StatusAsync("/billing/licence/download"));
        await Until.TrueAsync(
            async () => await database.OneAsync("SELECT count(*) FROM workflow_run WHERE type='renewal'") == "1",
            () => box.Log
        );
    }

    [Fact]
    public async Task Hosted_sign_in_never_chooses_the_first_shop_for_an_empty_code()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(db);
        await SignupTests.EnableAsync(box, provider);
        using var guest = new Browser(box.Address);
        var page = await guest.PostAsync(
            "/sign-in",
            new
            {
                shopCode = "  ",
                email = "ama@makola.test",
                password = "makola-owner",
            }
        );
        Assert.Contains("Enter your shop code", page);
        Assert.Equal(HttpStatusCode.Found, await guest.StatusAsync("/checkout"));
        await guest.PostAsync(
            "/sign-in",
            new
            {
                shopCode = "makola",
                email = "ama@makola.test",
                password = "makola-owner",
            }
        );
        Assert.Equal(HttpStatusCode.OK, await guest.StatusAsync("/checkout"));
    }

    internal static void SetKey(Box box, Key issuer) =>
        box.Settings["SHOPPER_LICENCE_SIGNING_KEY"] = JsonSerializer.Serialize(
            new
            {
                kty = "OKP",
                crv = "Ed25519",
                d = Base64Url.EncodeToString(issuer.Export(KeyBlobFormat.RawPrivateKey)),
                x = Base64Url.EncodeToString(issuer.PublicKey.Export(KeyBlobFormat.RawPublicKey)),
            }
        );

    internal static string Code(string digit) =>
        Base64Url.EncodeToString(
            JsonSerializer.SerializeToUtf8Bytes(new { machine = new string(digit[0], 64), key = new string('A', 43) })
        );
}
