using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class GuestStatementTests
{
    private const string Secret = "statement-links-local-integration-key";

    [Fact]
    public async Task A_v1_statement_is_scoped_counted_revocable_and_contains_no_staff_or_ledger_fields()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        var customer = await db.OneAsync("SELECT id FROM customer WHERE name='Esi Quaye'");
        var link = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            INSERT INTO statement_link(id,org_id,customer_id,period_from,period_to,expires_at,created_by)
            SELECT '{link}',org_id,'{customer}','2026-02-01','2026-02-28',now()+interval '1 day',id FROM "user" LIMIT 1;
            INSERT INTO credit_entry(org_id,customer_id,kind,amount,reason,occurred_at)
            SELECT org_id,id,'transfer',x.amount,'Private note',x.at::timestamptz FROM customer,
            (VALUES (10000,'2026-01-31 23:59Z'),(11000,'2026-02-01 00:00Z'),
                    (-500,'2026-02-28 23:59Z'),(99999,'2026-03-01 00:00Z')) x(amount,at)
            WHERE id='{customer}'
            """
        );
        await using var box = await Box.StartAsync(db);
        await box.KillAsync();
        box.Settings["SHOPPER_LINK_SECRET"] = Secret;
        await box.StartAsync();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string Token(Guid org, long expiry) =>
            V1(
                new
                {
                    linkId = link,
                    orgId = org,
                    customerId = customer,
                    from = "2026-02-01",
                    to = "2026-02-28",
                    exp = expiry,
                }
            );
        var token = Token(register.Scope.OrgId, now + 600000);
        var page = $"/statement/{token}";
        var api = $"/api/public/statements/{token}";
        using var guest = await box.Http.GetAsync(api);
        Assert.Equal(HttpStatusCode.OK, guest.StatusCode);
        Assert.True(guest.Headers.CacheControl!.NoStore);
        Assert.Equal("no-referrer", guest.Headers.GetValues("Referrer-Policy").Single());
        var json = await guest.Content.ReadAsStringAsync();
        using var statement = JsonDocument.Parse(json);
        var body = statement.RootElement;
        Assert.Equal(10000, body.GetProperty("opening").GetInt64());
        Assert.Equal(20500, body.GetProperty("closing").GetInt64());
        var entries = body.GetProperty("entries");
        Assert.Equal(2, entries.GetArrayLength());
        Assert.Equal(21000, entries[0].GetProperty("balance").GetInt64());
        Assert.DoesNotContain("Private note", json);
        Assert.DoesNotContain(customer, json);
        using var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        var html = await browser.ReadAsync(page);
        Assert.Contains("Esi Quaye", html);
        Assert.DoesNotContain("Ama", html);
        Assert.DoesNotContain("maySeeSales", html);
        Assert.StartsWith("%PDF-", await browser.ReadAsync(api + "/pdf"));
        foreach (
            var bad in new[] { token + "a", Token(Guid.CreateVersion7(), now + 600000), Token(register.Scope.OrgId, now - 1) }
        )
            Assert.Equal(HttpStatusCode.NotFound, await browser.StatusAsync($"/statement/{bad}"));
        Assert.Equal("3", await db.OneAsync("SELECT view_count FROM statement_link"));
        await browser.PostAsync($"/customers/{customer}/statements/{link}/revoke", new { });
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusAsync(page));
        Assert.Equal("3", await db.OneAsync("SELECT count(*) FROM audit_log WHERE command='statement.view'"));
        await db.RunAsync("ALTER TABLE statement_link RENAME TO unavailable_link");
        using var failed = await box.Http.GetAsync(api);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Contains("GET /api/public/statements/{token} failed", box.Log);
        Assert.DoesNotContain(token, box.Log);
    }

    private static string V1(object value)
    {
        var encoded = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(value));
        return encoded
            + "."
            + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.ASCII.GetBytes(encoded)));
    }
}
