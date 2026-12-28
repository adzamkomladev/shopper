using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Selling;

/// <summary>
/// Receipt numbers come from blocks the server gave this till, so two tills never print the same one. A till offline for
/// longer than its blocks last carries on in its own "X" series.
/// </summary>
internal static class ReceiptNumbers
{
    public static int LastUsed(SqliteConnection db, RegisterFile register) =>
        db.First(
            $"SELECT receipt_last_used FROM till_state WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}",
            r => r.GetInt32(0)
        );

    public static (string Number, bool Overflow) Take(SqliteConnection db, RegisterFile register)
    {
        EnsureState(db, register);
        var state = db.First(
            $"""
            SELECT branch_code, device_code, receipt_blocks, receipt_last_used, receipt_overflow_counter FROM till_state
            WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
            """,
            r =>
                (
                    Codes: new ReceiptCodes(
                        r.Text(0) ?? register.ReceiptCodes.BranchCode,
                        r.Text(1) ?? register.ReceiptCodes.DeviceCode
                    ),
                    Blocks: JsonSerializer.Deserialize(r.GetString(2), LocalJson.Default.ListReceiptBlock)!,
                    Used: r.GetInt32(3),
                    Overflow: r.GetInt64(4)
                )
        );
        var next = ReceiptNumber.Next(state.Blocks, state.Used);
        var number = next ?? state.Overflow + 1;
        db.Execute(
            $"""
            UPDATE till_state SET receipt_last_used = {next ?? state.Used},
              receipt_overflow_counter = {(next is null ? number : state.Overflow)}
            WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
            """
        );
        return (ReceiptNumber.Format(state.Codes.BranchCode, state.Codes.DeviceCode, number, next is null), next is null);
    }

    public static void Keep(SqliteConnection db, RegisterFile register, ReceiptAllocation given)
    {
        EnsureState(db, register);
        db.Execute(
            $"""
            UPDATE till_state SET branch_code = {given.BranchCode}, device_code = {given.DeviceCode},
              receipt_blocks = {JsonSerializer.Serialize([.. given.Blocks], LocalJson.Default.ListReceiptBlock)}
            WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
            """
        );
    }

    /// <summary>The one row holding this till's counters.</summary>
    public static void EnsureState(SqliteConnection db, RegisterFile register) =>
        db.Execute(
            $"""
            INSERT INTO till_state (id, org_id, device_id, branch_code, device_code)
            VALUES ({Guid.CreateVersion7()}, {register.OrgId}, {register.DeviceId}, {register.ReceiptCodes.BranchCode},
              {register.ReceiptCodes.DeviceCode})
            ON CONFLICT (org_id, device_id) DO NOTHING
            """
        );
}
