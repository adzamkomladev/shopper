using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Selling;

/// <summary>Everything a finished sale leaves on this till: the sale, its receipt, its stock movements and its upload.</summary>
internal static class SaleRows
{
    public static ReceiptDocument Record(
        SqliteConnection db,
        RegisterFile register,
        Cashier cashier,
        Shift shift,
        SaleEvent recorded,
        string? tin
    )
    {
        var sale = recorded.Sale;
        var receipt = ReceiptBuilder.Build(sale, Names(db, register, cashier, tin));
        db.Execute(
            $"""
            INSERT INTO local_sale (id, org_id, device_id, local_id, shift_id, payload, content_hash, receipt)
            VALUES ({sale.Id}, {sale.OrgId}, {sale.DeviceId}, {sale.LocalId}, {shift.Id},
              {JsonSerializer.Serialize(sale, DomainJson.Default.SaleSnapshot)}, {SaleEvents.ContentHash(sale)},
              {JsonSerializer.Serialize(receipt, DomainJson.Default.ReceiptDocument)})
            """
        );
        db.Execute($"INSERT INTO receipt_output (sale_id, org_id) VALUES ({sale.Id}, {sale.OrgId})");
        foreach (var line in sale.Lines)
        {
            db.Execute(
                $"""
                INSERT INTO sale_line (id, org_id, sale_id, payload)
                VALUES ({line.Id}, {sale.OrgId}, {sale.Id}, {JsonSerializer.Serialize(line, DomainJson.Default.SaleLine)})
                """
            );
            db.Execute(
                $"""
                INSERT INTO stock_movement (id, org_id, device_id, branch_id, product_id, sale_id, sale_line_id,
                  quantity_thousandths, reason, occurred_at)
                VALUES ({Guid.CreateVersion7()}, {sale.OrgId}, {sale.DeviceId}, {sale.BranchId}, {line.ProductId}, {sale.Id},
                  {line.Id}, {-line.Tax.QuantityThousandths}, 'sale', {sale.At})
                """
            );
        }
        Queue(db, register, sale.LocalId, JsonSerializer.Serialize(recorded, DomainJson.Default.SaleEvent));
        return receipt;
    }

    /// <summary>Puts a sale in line for the server, after everything already waiting.</summary>
    public static void Queue(SqliteConnection db, RegisterFile register, Guid localId, string recorded)
    {
        var next = db.First(
            $"""
            UPDATE till_state SET last_outbox_seq = last_outbox_seq + 1
            WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} RETURNING last_outbox_seq
            """,
            r => r.GetInt64(0)
        );
        db.Execute(
            $"""
            INSERT INTO outbox (id, org_id, device_id, local_id, local_seq, event)
            VALUES ({Guid.CreateVersion7()}, {register.OrgId}, {register.DeviceId}, {localId}, {next}, {recorded})
            """
        );
    }

    private static ReceiptNames Names(SqliteConnection db, RegisterFile register, Cashier cashier, string? tin)
    {
        var chosen = db.First(
            $"SELECT payload FROM till_setting WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}",
            r => JsonSerializer.Deserialize(r.GetString(0), LocalJson.Default.RegisterSetting)
        );
        return new ReceiptNames(
            Org: register.ShopName,
            Tin: tin,
            Branch: chosen?.StoreName ?? register.BranchName,
            Device: chosen?.RegisterName ?? register.RegisterName,
            Cashier: cashier.Name
        );
    }
}
