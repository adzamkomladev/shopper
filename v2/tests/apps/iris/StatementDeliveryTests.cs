using System.Net;
using System.Text.RegularExpressions;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class StatementDeliveryTests
{
    [Fact]
    public async Task Monthly_statements_reach_registered_contacts_with_revocable_links_once_across_restart()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        var month = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
        var customer = await db.OneAsync("SELECT id FROM customer WHERE name='Esi Quaye'");
        await db.RunAsync(
            $"""
            UPDATE customer SET email='esi@shop.test' WHERE id='{customer}';
            INSERT INTO credit_entry(org_id,customer_id,kind,amount,reason,occurred_at)
            SELECT org_id,id,'transfer',1000000,'opening',now()-interval '95 days' FROM customer WHERE id='{customer}';
            INSERT INTO statement_delivery(org_id,customer_id,channel,period_from,period_to,status)
            SELECT org_id,id,'sms','{month.AddMonths(-4):yyyy-MM-dd}','{month.AddMonths(-3).AddDays(
                -1
            ):yyyy-MM-dd}','sent' FROM customer WHERE id='{customer}';
            """
        );
        using var mail = new FakePaystack();
        using var sms = new FakePaystack();
        await using var box = await Box.StartAsync(db);
        ShopAccountTests.Texts(box, sms);
        sms.Answers[ShopAccountTests.Send] = () => (200, """{"status":"success","data":[{"id":"sms-123"}]}""");
        await SignupTests.EnableAsync(box, mail);
        using var browser = new Browser(box.Address);
        await browser.PostAsync(
            "/sign-in",
            new
            {
                shopCode = "makola",
                email = "ama@makola.test",
                password = "makola-owner",
            }
        );
        var settings = new
        {
            schedule = "monthly",
            day = 1,
            channels = new[] { "sms", "email" },
            minBalance = "5",
        };
        Assert.Equal("{\"started\":true}", await browser.PostAsync("/customers/statements/schedule", settings));
        await Until.TrueAsync(
            () =>
                Task.FromResult(
                    mail.Asked.Count(a => a.Path == "/emails") == 1 && sms.Asked.Count(a => a.Path == ShopAccountTests.Send) == 1
                ),
            () => box.Log,
            seconds: 20
        );
        await Until.TrueAsync(
            async () =>
                await db.OneAsync(
                    $"SELECT count(*) FROM statement_delivery WHERE customer_id='{customer}' AND period_from='{month.AddMonths(-1):yyyy-MM-dd}' AND status='sent'"
                ) == "2",
            () => box.Log
        );
        var email = mail.Asked.Single(a => a.Path == "/emails").Body!;
        var text = sms.Asked.Single(a => a.Path == ShopAccountTests.Send).Body!;
        Assert.Contains("esi@shop.test", email.ToJsonString());
        var attachment = Assert.Single(email["attachments"]!.AsArray())!;
        Assert.Equal(
            $"statement-{month.AddMonths(-1):yyyy-MM-dd}-{month.AddDays(-1):yyyy-MM-dd}.pdf",
            (string?)attachment["filename"]
        );
        var pdf = System.Text.Encoding.ASCII.GetString(Convert.FromBase64String((string)attachment["content"]!));
        Assert.StartsWith("%PDF", pdf);
        Assert.Contains("%%EOF", pdf);
        Assert.Equal(
            "0",
            await db.OneAsync($"SELECT coalesce(sum(view_count),0) FROM statement_link WHERE customer_id='{customer}'")
        );
        Assert.Equal("233244111222", (string?)text["recipients"]![0]);
        Assert.Equal(
            new[] { "email|sent", "sms|sms-123" },
            await db.RowsAsync(
                $"SELECT concat_ws('|',channel,provider_reference) FROM statement_delivery WHERE customer_id='{customer}' AND period_from='{month.AddMonths(-1):yyyy-MM-dd}' ORDER BY channel"
            )
        );
        var links = new[] { Link(email.ToJsonString()), Link((string)text["message"]!) };
        Assert.Equal(
            "2",
            await db.OneAsync(
                $"SELECT count(*) FROM statement_delivery WHERE customer_id='{customer}' AND period_from='{month.AddMonths(-1):yyyy-MM-dd}' AND status='sent'"
            )
        );
        foreach (var link in links)
        {
            var token = new Uri(link).AbsolutePath.Split('/').Last();
            using var response = await box.Http.GetAsync($"/api/public/statements/{token}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("Esi Quaye", await response.Content.ReadAsStringAsync());
            Assert.DoesNotContain(
                token,
                await db.OneAsync("SELECT string_agg(concat_ws('|',payload::text,before::text,after::text),'') FROM audit_log")
            );
        }
        await box.KillAsync();
        await box.StartAsync();
        Assert.Equal("{\"started\":true}", await browser.PostAsync("/customers/statements/schedule", settings));
        await Task.Delay(2000);
        Assert.Single(mail.Asked, a => a.Path == "/emails");
        Assert.Single(sms.Asked, a => a.Path == ShopAccountTests.Send);
        foreach (var (link, channel) in links.Zip(new[] { "email", "sms" }))
        {
            var token = new Uri(link).AbsolutePath.Split('/').Last();
            var id = await db.OneAsync(
                $"SELECT link_id FROM statement_delivery WHERE customer_id='{customer}' AND channel='{channel}' AND period_from='{month.AddMonths(-1):yyyy-MM-dd}'"
            );
            await browser.PostAsync($"/customers/{customer}/statements/{id}/revoke", new { });
            using var response = await box.Http.GetAsync($"/api/public/statements/{token}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task Hosted_missing_sms_configuration_marks_delivery_failed()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        var month = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
        await db.RunAsync(
            $"""
            INSERT INTO credit_entry(org_id,customer_id,kind,amount,reason,occurred_at)
            SELECT org_id,id,'transfer',1000000,'opening',now()-interval '95 days' FROM customer WHERE name='Esi Quaye';
            INSERT INTO statement_delivery(org_id,customer_id,channel,period_from,period_to,status)
            SELECT org_id,id,'sms','{month.AddMonths(-4):yyyy-MM-dd}','{month.AddMonths(-3).AddDays(
                -1
            ):yyyy-MM-dd}','sent' FROM customer WHERE name='Esi Quaye';
            """
        );
        using var mail = new FakePaystack();
        await using var box = await Box.StartAsync(db);
        await SignupTests.EnableAsync(box, mail);
        using var browser = new Browser(box.Address);
        await browser.PostAsync(
            "/sign-in",
            new
            {
                shopCode = "makola",
                email = "ama@makola.test",
                password = "makola-owner",
            }
        );
        Assert.Equal(
            "{\"started\":true}",
            await browser.PostAsync(
                "/customers/statements/schedule",
                new
                {
                    schedule = "monthly",
                    day = 1,
                    channels = new[] { "sms" },
                    minBalance = "5",
                }
            )
        );
        await Until.TrueAsync(
            async () =>
                await db.OneAsync(
                    $"SELECT count(*) FROM statement_delivery WHERE period_from='{month.AddMonths(-1):yyyy-MM-dd}' AND status='failed'"
                ) == "1",
            () => box.Log
        );
    }

    private static string Link(string text) => Regex.Match(text, @"http://127\.0\.0\.1:[0-9]+/statement/[A-Za-z0-9_.-]+").Value;
}
