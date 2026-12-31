using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class MoveClientTests
{
    [Fact]
    public async Task Native_handshake_reports_a_move_in_progress_without_allocating_receipts()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await database.RunAsync(
            $"INSERT INTO cloud_move(org_id,status,cloud_url) VALUES ('{register.Scope.OrgId}','importing','https://destination.example.test')"
        );
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(
            box.Address,
            new ServerTrust(null),
            new DeviceCredential(register.Scope.DeviceId, register.Token)
        );
        var refusal = await Assert.ThrowsAsync<ServerRefused>(() =>
            client.HandshakeAsync(new HandshakeRequest(Guid.CreateVersion7(), "test", Protocol.Version, 1500))
        );
        Assert.Equal("MOVING", refusal.Code);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM receipt_block"));
    }
}
