using System.Text.Json;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Application.Sales;

/// <summary>
/// Takes a register's queued sales. Each sale stands alone: one that is refused is named with its reason and the rest go
/// through. A database failure stops the batch instead, so the till keeps everything and tries again.
/// </summary>
public sealed class SaleUpload(SaleAcceptance sales, ReceiptBlocks receipts, OfflineSessions sessions)
{
    public const int LargestBatch = 200;

    public async Task<PushResponse> AcceptAsync(
        RegisterScope register,
        PushRequest upload,
        string appVersion,
        CancellationToken ct
    )
    {
        if (
            upload.Proofs.Count > LargestBatch
            || upload.Events.Count > LargestBatch
            || upload.Proofs.DistinctBy(p => p.SessionId).Count() != upload.Proofs.Count
        )
            throw new RuleException("MALFORMED", "The upload is not one this server can read.");
        var proofs = upload.Proofs.ToDictionary(p => p.SessionId);
        var checkedSessions = new HashSet<Guid>();
        var (accepted, rejected) = (new List<AcceptedSale>(), new List<RejectedSale>());
        // The whole batch must be readable before any of it is recorded.
        foreach (var (id, raw) in upload.Events.Select(e => (IdOf(e), e)).ToList())
        {
            try
            {
                var sale = SaleEvents.Decode(raw);
                var proof = proofs.GetValueOrDefault(sale.Sale.SessionId);
                if (proof is not null && !checkedSessions.Contains(proof.SessionId))
                {
                    var follows = proof.Offline is null || proof.Proof.EndsWith($".{proof.SessionId}", StringComparison.Ordinal);
                    if (!follows || (!await sessions.BringAsync(register, proof, appVersion, ct) && proof.Offline is not null))
                        throw new RuleException("INVALID_SESSION", "This offline sign-in could not be verified.");
                    checkedSessions.Add(proof.SessionId);
                }
                accepted.Add(await sales.AcceptAsync(register, sale, proof?.Proof ?? "", ct));
            }
            catch (RuleException refused) when (refused.Code != "MOVING")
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
