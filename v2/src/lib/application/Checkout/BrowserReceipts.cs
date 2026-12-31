using Shopper.Application.Registers;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

/// <summary>A browser register draws from its own blocks like any other, so its numbers never meet a till's.</summary>
internal static class BrowserReceipts
{
    public static async Task<string> NextAsync(CommandScope scope, Guid deviceId, CancellationToken ct)
    {
        var used = await scope.Db.FirstAsync(
            $"SELECT receipt_used FROM device WHERE org_id = {scope.OrgId} AND id = {deviceId} FOR UPDATE",
            r => r.GetInt32(0),
            ct
        );
        var (allocation, _) = await ReceiptBlocks.TopUpAsync(scope, deviceId, used, ct);
        var next = ReceiptNumber.Next(allocation.Blocks, used)!.Value;
        await scope.Db.ExecuteAsync(
            $"UPDATE device SET receipt_used = {next} WHERE org_id = {scope.OrgId} AND id = {deviceId}",
            ct
        );
        return ReceiptNumber.Format(allocation.BranchCode, allocation.DeviceCode, next, false);
    }
}
