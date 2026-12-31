using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed partial class SessionGrantTests
{
    [Theory]
    [InlineData("")]
    [InlineData("parent")]
    [InlineData("child")]
    public async Task Existing_offline_child_can_upload_after_archive_strips_both_session_tokens(string revoked)
    {
        await using var shop = await GrantedShop.OpenAsync();
        var grant = SignedGrant.Sign(Key, shop.Claims());
        var child = Guid.CreateVersion7();
        var proof = OfflineRegister.ProofOf(child);
        var session = OfflineRegister.Session();
        var request = new JsonObject
        {
            ["proof"] = proof,
            ["offline"] = session.DeepClone(),
            ["grant"] = grant,
        };
        Assert.True((await shop.Till.PostAsync("/api/sync/sessions", request))["adopted"]!.GetValue<bool>());
        Assert.Equal("accepted", await PushAsync(0));
        await shop.Database.RunAsync("UPDATE cashier_session SET token_hash=DEFAULT");
        if (revoked != "")
            await shop.Database.RunAsync(
                $"UPDATE cashier_session SET revoked_at=now() WHERE id='{(revoked == "parent" ? Id : child.ToString())}'"
            );
        Assert.Equal(revoked == "" ? "accepted" : "INVALID_SESSION", await PushAsync(1));
        Assert.Equal(revoked == "" ? "2" : "1", await shop.Database.OneAsync("SELECT count(*) FROM sale"));
        Assert.Equal(
            "1",
            await shop.Database.OneAsync("SELECT count(*) FROM cashier_session WHERE parent_session_id IS NOT NULL")
        );

        async Task<string> PushAsync(int index)
        {
            var sold = Golden.Sales[index].Raw["event"]!.DeepClone();
            sold["sale"]!["sessionId"] = child.ToString();
            var body = new JsonObject
            {
                ["requestId"] = Guid.CreateVersion7().ToString(),
                ["protocol"] = Protocol.Version,
                ["receiptLastUsed"] = 0,
                ["events"] = new JsonArray(sold),
                ["proofs"] = new JsonArray(
                    new JsonObject
                    {
                        ["sessionId"] = child.ToString(),
                        ["proof"] = proof,
                        ["grant"] = grant,
                        ["offline"] = session.DeepClone(),
                    }
                ),
            };
            var answer = await shop.Till.PostAsync("/api/sync/push", body);
            return answer["accepted"]!.AsArray().Count == 1 ? "accepted" : answer["rejected"]![0]!["code"]!.GetValue<string>();
        }
    }
}
