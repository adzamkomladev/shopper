using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Registers;

/// <summary>Hands each register its own ranges of receipt numbers, so it can number sales while it is offline.</summary>
public sealed class ReceiptBlocks(CommandRunner commands)
{
    private const int Width = 1_000;
    private const int Ahead = 2;

    /// <summary>How far past the last issued number a register may be after the server is restored from a backup.</summary>
    private const int RestoreSlack = 10_000;

    public Task<ReceiptAllocation> IssueAsync(RegisterScope register, int lastUsed, string appVersion, CancellationToken ct) =>
        commands.RunAsync(
            "device.receipts.issue",
            register.Context(appVersion),
            async scope =>
            {
                var (allocation, changed) = await TopUpAsync(scope, register.DeviceId, lastUsed, ct);
                return new Outcome<ReceiptAllocation>(allocation, changed ? new AuditDetails(View(allocation, lastUsed)) : null);
            },
            ct
        );

    /// <summary>Keeps two blocks beyond the last used number. Blocks are issued in order, so a restored server re-issues the same ones.</summary>
    internal static async Task<(ReceiptAllocation Allocation, bool Changed)> TopUpAsync(
        CommandScope scope,
        Guid deviceId,
        int lastUsed,
        CancellationToken ct
    )
    {
        var device = await scope.Db.FirstAsync(
            $"""
            SELECT d.receipt_last, d.receipt_used, d.code, b.code FROM device d
            JOIN branch b ON b.org_id = d.org_id AND b.id = d.branch_id
            WHERE d.org_id = {scope.OrgId} AND d.id = {deviceId} FOR UPDATE OF d
            """,
            r => (Last: r.GetInt32(0), Used: r.GetInt32(1), Code: r.GetString(2), Branch: r.GetString(3)),
            ct
        );
        if (lastUsed < 0 || lastUsed > device.Last + RestoreSlack)
            throw new RuleException("RECEIPT_CURSOR", "This register's receipt numbers are ahead of the server. Call support.");
        var used = Math.Max(lastUsed, device.Used);
        var last = device.Last;
        // Blocks are contiguous and one width wide, so the end of the second block still unused is arithmetic.
        var target = Math.Max(last, (used / Width + Ahead) * Width);
        for (; last < target; last += Width)
            await scope.Db.ExecuteAsync(
                $"""INSERT INTO receipt_block (org_id, device_id, start, "end") VALUES ({scope.OrgId}, {deviceId}, {last + 1}, {last + Width})""",
                ct
            );
        var changed = last != device.Last || used != device.Used;
        if (changed)
            await scope.Db.ExecuteAsync(
                $"UPDATE device SET receipt_last = {last}, receipt_used = {used} WHERE org_id = {scope.OrgId} AND id = {deviceId}",
                ct
            );
        var blocks = await scope.Db.QueryAsync(
            $"""SELECT start, "end" FROM receipt_block WHERE org_id = {scope.OrgId} AND device_id = {deviceId} AND "end" > {used} ORDER BY start""",
            r => new ReceiptBlock(r.GetInt32(0), r.GetInt32(1)),
            ct
        );
        return (new ReceiptAllocation(device.Branch, device.Code, blocks), changed);
    }

    private static JsonObject View(ReceiptAllocation allocation, int lastUsed) =>
        new()
        {
            ["branchCode"] = allocation.BranchCode,
            ["lastUsed"] = lastUsed,
            ["deviceCode"] = allocation.DeviceCode,
            ["blocks"] = new JsonArray([
                .. allocation.Blocks.Select(b => new JsonObject { ["start"] = b.Start, ["end"] = b.End }),
            ]),
        };
}
