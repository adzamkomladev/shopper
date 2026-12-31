using Shopper.Contracts;
using Shopper.Sync;

namespace Shopper.Desktop.Registers;

/// <summary>Joins this computer to a shop with the six digits a manager reads from the back office.</summary>
public static class Enrolment
{
    public static async Task<RegisterFile> JoinAsync(
        RegisterHome home,
        Uri server,
        string code,
        string name,
        CancellationToken ct = default
    )
    {
        var slug = ServerTrust.ShopCode(server);
        var origin = new Uri(server.GetLeftPart(UriPartial.Authority));
        var certificate = slug is null ? await ServerTrust.PinAsync(origin, ct) : null;
        using var client = new ShopClient(origin, new ServerTrust(certificate));
        var shop = await client.ShopAsync(ct, slug);
        if (shop.Protocol != Protocol.Version)
            throw new ServerRefused(409, "PROTOCOL", "This till and the server are different versions. Update the older one.");
        var made = await client.EnrollAsync(new EnrollRequest(shop.OrgId, code, name.Trim()), ct);
        var register = new RegisterFile(
            2,
            origin,
            certificate,
            shop.OrgId,
            made.DeviceId,
            made.BranchId,
            made.StoreId,
            shop.Name,
            made.BranchName,
            name.Trim(),
            made.ReceiptCodes,
            Sealing.Seal(Sealing.New(made.DeviceToken))
        );
        // Data left from an earlier enrolment has another key and belongs to another register. It is kept, not reused.
        if (File.Exists(home.Database))
            File.Move(home.Database, $"{home.Database}.{DateTime.UtcNow:yyyyMMddHHmmss}");
        home.Save(register);
        return register;
    }
}
