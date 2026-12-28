using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Access;

/// <param name="DocumentId">The refund or sale that uses it. The same document sent again is not a second use.</param>
internal sealed record ApprovalUse(
    Guid Id,
    string Kind,
    Guid DeviceId,
    Guid DocumentId,
    long Amount,
    DateTimeOffset At,
    Guid? SaleId = null
);

/// <summary>
/// A manager's approval given from elsewhere, which v1 tills could ask for. v2 does not ask for new ones, but takes the
/// documents that were made under one.
/// </summary>
internal static class RemoteApprovals
{
    public const string Refused = "APPROVAL";

    /// <summary>Uses it up in the transaction that accepts the document.</summary>
    /// <returns>The manager who approved it.</returns>
    public static async Task<Guid> UseAsync(CommandScope scope, ApprovalUse use, CancellationToken ct)
    {
        var found = await scope.Db.FirstAsync(
            $"""
            SELECT status, decided_by, consumed_by, kind, device_id, (subject->>'saleId')::uuid, (subject->>'amount')::bigint
            FROM approval_request WHERE org_id = {scope.OrgId} AND id = {use.Id} FOR UPDATE
            """,
            r => new
            {
                Status = r.GetString(0),
                By = r.Maybe<Guid>(1),
                UsedBy = r.Maybe<Guid>(2),
                For = (r.GetString(3), r.GetGuid(4)),
                SaleId = r.Maybe<Guid>(5),
                Amount = r.GetInt64(6),
            },
            ct
        );
        var wrong = found switch
        {
            null => "is unknown",
            { Status: "pending" } => "was not answered",
            { Status: not "approved" } => $"was {found.Status}",
            { UsedBy: { } other } when other != use.DocumentId => "was already used",
            _ when found.For != (use.Kind, use.DeviceId) => "was for something else",
            _ when found.Amount != use.Amount || (use.SaleId is not null && found.SaleId != use.SaleId) =>
                "does not match this sale and amount",
            _ => null,
        };
        if (wrong is not null)
            throw new RuleException(Refused, $"The manager's approval {wrong}.");
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE approval_request SET consumed_at = coalesce(consumed_at, {use.At}), consumed_by = {use.DocumentId}
            WHERE org_id = {scope.OrgId} AND id = {use.Id}
            """,
            ct
        );
        return found!.By!.Value;
    }
}
