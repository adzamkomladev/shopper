using System.Net;
using System.Security.Cryptography;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ReviewDocumentTests
{
    [Fact]
    public async Task Only_the_reviewer_sees_current_evidence_and_unaltered_director_scans()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartHostAsync(db, "dahlia");
        await box.KillAsync();
        box.Settings["SHOPPER_PLATFORM_ORG"] = await db.OneAsync("SELECT id FROM org");
        await OperatorTests.SeedAsync(db);
        var org = await db.OneAsync("SELECT id FROM org WHERE slug='ansa'");
        var scan = Guid.CreateVersion7();
        var original = "%PDF-1.4 director copy"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(original));
        await db.RunAsync(
            $$"""
            INSERT INTO asset(id,org_id,purpose,visibility,bucket,key,file_name,content_type,size_bytes,sha256)
            VALUES ('{{scan}}','{{org}}','kyb_document','private','receipts','receipts/kyb/{{scan}}','front.pdf','application/pdf',
              {{original.Length}},'{{hash}}');
            UPDATE kyb_case SET submitted_at=now(),settlement_bank='030100',
              directors='[{"name":"Kofi Ameyaw","ghanaCard":"GHA-123456789-0","cardExpiresOn":"2032-05-01","cardAssetId":"{{scan}}"}]',
              checks='[{"check":"registration_number","ok":true}]'
            WHERE org_id='{{org}}';
            """
        );
        using var store = new ReceiptBucket(box, "auto");
        var key = $"/receipts/{org}/receipts/kyb/{scan}";
        store.Put(key, original);
        await box.StartAsync();
        using var staff = new Browser(box.Address);
        await staff.PostAsync(
            "/sign-in",
            new
            {
                shopCode = "makola",
                email = "ama@makola.test",
                password = "makola-owner",
            }
        );
        const string url = "/platform/tenants/ansa";
        var file = await staff.ReadAsync(url);
        Assert.Contains("Kofi Ameyaw", file);
        Assert.Contains("2032-05-01", file);
        Assert.Contains("030100", file);
        Assert.Contains("registration_number", file);
        Assert.DoesNotContain("GHA-123456789-0", file);
        var link = $"{url}/documents/{scan}?version=2";
        using var download = await staff.GetAsync(link);
        Assert.Equal("%PDF-1.4 director copy", await download.Content.ReadAsStringAsync());
        Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal($"director_card-{scan}.pdf", download.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal(HttpStatusCode.NotFound, await staff.StatusAsync($"{url}/documents/{scan}?version=1"));
        store.Put(key, new byte[original.Length]);
        Assert.Equal(HttpStatusCode.NotFound, await staff.StatusAsync(link));
        store.Put(key, original);
        await db.RunAsync(
            "DELETE FROM role_permission WHERE permission_id IN (SELECT id FROM permission WHERE code='platform.kyb.review')"
        );
        Assert.DoesNotContain("Kofi Ameyaw", await staff.ReadAsync(url));
        Assert.Equal(HttpStatusCode.Forbidden, await staff.StatusAsync(link));
    }
}
