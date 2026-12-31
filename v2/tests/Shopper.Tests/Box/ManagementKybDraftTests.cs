using System.Security.Cryptography;
using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementKybDraftTests
{
    [Fact]
    public async Task Owner_saves_a_draft_adds_two_directors_and_submits_the_complete_case()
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
            bucket.Put(register.Scope.OrgId, id, bytes);
        await box.KillAsync();
        await box.StartAsync();
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var draft = new Dictionary<string, string>
        {
            ["businessName"] = "Test Market",
            ["registrationNumber"] = "CS123456",
            ["tin"] = "C0012345678",
            ["settlementBank"] = "030100",
            ["settlementAccount"] = "0123456789",
            ["registrationAssetId"] = ids[0].ToString(),
            ["tinAssetId"] = ids[1].ToString(),
            ["registrationExpiresOn"] = "",
            ["tinExpiresOn"] = "",
        };
        await client.SubmitAsync(new DeskEdit("kyb", "draft", Guid.CreateVersion7(), "", "", draft), owner.Token);
        Assert.Equal("draft", await database.OneAsync($"SELECT status FROM kyb_case WHERE org_id='{register.Scope.OrgId}'"));
        for (var i = 0; i < 2; i++)
        {
            var row = Assert.Single((await client.DeskAsync("kyb", "", "", 0, owner.Token)).Rows);
            var values = new Dictionary<string, string>
            {
                ["director"] = $"Director {i}",
                ["ghanaCard"] = $"GHA-12345678{i}-0",
                ["cardExpiresOn"] = "2035-01-01",
                ["cardAssetId"] = ids[i + 2].ToString(),
            };
            await client.SubmitAsync(
                new DeskEdit("kyb", "director", Guid.CreateVersion7(), row.Id, row.Version, values),
                owner.Token
            );
        }
        var current = Assert.Single((await client.DeskAsync("kyb", "", "", 0, owner.Token)).Rows);
        await client.SubmitAsync(
            new DeskEdit("kyb", "send", Guid.CreateVersion7(), current.Id, current.Version, new()),
            owner.Token
        );
        Assert.Equal(
            "2",
            await database.OneAsync($"SELECT jsonb_array_length(directors) FROM kyb_case WHERE org_id='{register.Scope.OrgId}'")
        );
        Assert.Equal("1", await database.OneAsync($"SELECT version FROM kyb_case WHERE org_id='{register.Scope.OrgId}'"));
    }
}
