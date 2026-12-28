using System.Text.Json;
using Npgsql;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Application.Sales;

/// <summary>
/// Takes a register's queued sales. Each sale stands alone: one that is refused is named with its reason and the rest go
/// through. A database failure stops the batch instead, so the till keeps everything and tries again.
/// </summary>
public sealed class SaleUpload(SaleAcceptance sales, ReceiptBlocks receipts)
{
    public const int LargestBatch = 200;

    public async Task<PushResponse> AcceptAsync(
        RegisterScope register,
        PushRequest upload,
        string appVersion,
        CancellationToken ct
    )
    {
        if (upload.Events.Count > LargestBatch || upload.Proofs.DistinctBy(p => p.SessionId).Count() != upload.Proofs.Count)
            throw new RuleException("MALFORMED", "The upload is not one this server can read.");
        var proofs = upload.Proofs.ToDictionary(p => p.SessionId, p => p.Proof);
        var (accepted, rejected) = (new List<AcceptedSale>(), new List<RejectedSale>());
        // The whole batch must be readable before any of it is recorded.
        foreach (var (id, raw) in upload.Events.Select(e => (IdOf(e), e)).ToList())
        {
            try
            {
                var sale = SaleEvents.Decode(raw);
                accepted.Add(await sales.AcceptAsync(register, sale, proofs.GetValueOrDefault(sale.Sale.SessionId, ""), ct));
            }
            catch (RuleException refused)
            {
                rejected.Add(new RejectedSale(id, refused.Code, refused.Message));
            }
            catch (PostgresException taken) when (taken.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                rejected.Add(new RejectedSale(id, "CONFLICT", "A part of this sale was already recorded under another sale."));
            }
        }
        var allocation = await receipts.IssueAsync(register, upload.ReceiptLastUsed, appVersion, ct);
        return new PushResponse(upload.RequestId, accepted, rejected, allocation);
    }

    private static Guid IdOf(JsonElement raw) =>
        raw.ValueKind == JsonValueKind.Object
        && raw.TryGetProperty("sale", out var sale)
        && sale.ValueKind == JsonValueKind.Object
        && sale.TryGetProperty("localId", out var id)
        && id.ValueKind == JsonValueKind.String
        && id.TryGetGuid(out var localId)
            ? localId
            : throw new RuleException("MALFORMED", "The upload is not one this server can read.");
}
