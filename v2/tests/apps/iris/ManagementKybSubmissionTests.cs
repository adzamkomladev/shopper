using System.Security.Cryptography;
using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementKybSubmissionTests
{
    [Fact]
    public async Task Owner_submits_verified_evidence_once_and_mismatched_or_duplicate_documents_are_refused()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var office = await Office.CreateAsync(database);
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.CreateVersion7()).ToArray();
        var bytes = "%PDF-1.4 evidence"u8.ToArray();
        var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await database.RunAsync(
            string.Join(
                "\n",
                ids.Select(id => $"""
                    INSERT INTO asset(id,org_id,purpose,visibility,bucket,key,file_name,content_type,size_bytes,sha256,verified_sha256)
                    VALUES('{id}','{register.Scope.OrgId}','kyb_document','private','receipts','receipts/kyb/{id}','evidence.pdf','application/pdf',{bytes.Length},'{digest}','{digest}');
                    """
                )
            )
        );
        using var provider = new FakePaystack();
        provider.Answers["/bank"] = () =>
            (200, """{"status":true,"data":[{"code":"030100","name":"Example Bank","active":true}]}""");
        await using var box = await Box.StartAsync(database, provider.Address);
        box.Settings["SHOPPER_PLATFORM_ORG"] = office.ToString();
        using var bucket = new OfficeBucket(box);
        foreach (var id in ids)
            bucket.Put(register.Scope.OrgId, id, id == ids[3] ? "wrong evidence"u8.ToArray() : bytes);
        await box.KillAsync();
        await box.StartAsync();
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var values = new Dictionary<string, string>
        {
            ["businessName"] = "Test Market",
            ["registrationNumber"] = "CS123456",
            ["tin"] = "C0012345678",
            ["settlementBank"] = "030100",
            ["settlementAccount"] = "0123456789",
            ["director"] = "Ama Mensah",
            ["ghanaCard"] = "GHA-123456789-0",
            ["cardExpiresOn"] = "2035-01-01",
            ["registrationAssetId"] = ids[0].ToString(),
            ["tinAssetId"] = ids[1].ToString(),
            ["cardAssetId"] = ids[3].ToString(),
            ["registrationExpiresOn"] = "",
            ["tinExpiresOn"] = "",
        };
        DeskEdit Submit() => new("kyb", "submit", Guid.CreateVersion7(), "", "", values);
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Submit(), cashier.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Submit(), owner.Token));
        values["cardAssetId"] = ids[0].ToString();
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Submit(), owner.Token));
        Assert.Equal(
            "0",
            await database.OneAsync($"SELECT count(*) FROM kyb_case WHERE org_id='{register.Scope.OrgId}' AND status<>'draft'")
        );
        values["cardAssetId"] = ids[2].ToString();
        var request = Submit();
        await client.SubmitAsync(request, owner.Token);
        await client.SubmitAsync(request, owner.Token);
        Assert.Equal("1", await database.OneAsync($"SELECT version FROM kyb_case WHERE org_id='{register.Scope.OrgId}'"));
        await Until.TrueAsync(
            async () =>
                await database.OneAsync($"SELECT status FROM kyb_case WHERE org_id='{register.Scope.OrgId}'") == "in_review",
            () => box.Log,
            20
        );
        await using var dahlia = await box.StartSiblingAsync("dahlia");
        using var reviewer = new Browser(dahlia.Address);
        await reviewer.PostAsync(
            "/sign-in",
            new
            {
                shopCode = "review-office",
                email = "reviewer@office.test",
                password = "makola-owner",
            }
        );
        await reviewer.PostAsync(
            "/platform/tenants/makola/decision",
            new
            {
                version = 1,
                decision = "rejected",
                note = "Please correct the certificate.",
            }
        );
        Assert.Equal("rejected", await database.OneAsync($"SELECT status FROM kyb_case WHERE org_id='{register.Scope.OrgId}'"));
        var audit = string.Join(
            " ",
            await database.RowsAsync($"SELECT payload::text FROM audit_log WHERE org_id='{register.Scope.OrgId}'")
        );
        Assert.DoesNotContain("0123456789", audit);
        Assert.DoesNotContain("GHA-123456789-0", audit);
        Assert.DoesNotContain("C0012345678", audit);
    }
}
