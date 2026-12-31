using System.Text.Json;
using Npgsql;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;

namespace Shopper.Application.Fiscal;

/// <summary>The marks a snapshot does not carry. A register learns only about the papers it issued itself.</summary>
public static class FiscalMarks
{
    public static async Task<SignaturesReply> ForAsync(
        NpgsqlDataSource source,
        RegisterScope register,
        SignaturesRequest asked,
        CancellationToken ct
    )
    {
        if (asked.SaleIds.Count > SignaturesRequest.Most || asked.RefundIds.Count > SignaturesRequest.Most)
            throw new RuleException("MALFORMED", $"Ask for at most {SignaturesRequest.Most} sales and refunds at a time.");
        Guid[] sales = [.. asked.SaleIds];
        Guid[] refunds = [.. asked.RefundIds];
        await using var db = await source.OpenConnectionAsync(ct);
        var marks = await db.QueryAsync(
            $"""
            SELECT f.id,f.sale_id,f.refund_id,f.sdc_id,f.sdc_counter,f.signature,f.qr,f.signed_at FROM fiscal_doc f
            JOIN sale s ON s.org_id=f.org_id AND s.id=f.sale_id AND s.device_id={register.DeviceId}
            WHERE f.org_id={register.OrgId} AND f.store_id={register.StoreId} AND f.status='accepted' AND f.sale_id=ANY({sales})
            UNION ALL
            SELECT f.id,f.sale_id,f.refund_id,f.sdc_id,f.sdc_counter,f.signature,f.qr,f.signed_at FROM fiscal_doc f
            JOIN refund r ON r.org_id=f.org_id AND r.id=f.refund_id AND r.device_id={register.DeviceId}
            WHERE f.org_id={register.OrgId} AND f.store_id={register.StoreId} AND f.status='accepted' AND f.refund_id=ANY({refunds})
            """,
            r =>
                FiscalLane.Signed(
                    r.GetGuid(0),
                    (r.Maybe<Guid>(1), r.Maybe<Guid>(2)),
                    new(r.GetString(3), r.GetInt64(4), r.GetString(5), r.GetString(6), r.GetFieldValue<DateTimeOffset>(7))
                ),
            ct
        );
        return new([.. marks.Select(mark => mark.Payload.Deserialize(ContractsJson.Default.JsonElement))]);
    }
}
