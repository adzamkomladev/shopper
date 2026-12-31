using Shopper.Contracts;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

/// <param name="Lapsed">Older than an hour, so others may have been given what it set aside.</param>
/// <summary>Money or points set aside on a customer's account for one payment.</summary>
internal sealed record Hold(
    Guid Id,
    Guid CustomerId,
    string Kind,
    long? Amount,
    int? Points,
    long? PointValue,
    string Status,
    Guid DeviceId,
    Guid BranchId,
    Guid CashierId,
    bool Lapsed = false,
    DateTimeOffset? RetiredHoldStart = null
)
{
    /// <summary>What the hold pays. A point is worth what it was when the hold was taken.</summary>
    public long Worth => Amount ?? Loyalty.Worth(Points!.Value, PointValue!.Value);

    public HoldView View =>
        Kind == TenderKinds.Credit
            ? new HoldView(Id, CustomerId, Kind, Amount, Status)
            : new HoldView(Id, CustomerId, Kind, null, Status, Points, Worth);

    /// <summary>Locked until the command ends, so it cannot be spent twice.</summary>
    public static Task<Hold?> FindAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"""
            SELECT id, customer_id, kind, amount, points, point_value, status, device_id, branch_id, cashier_id,
              created_at <= now() - interval '1 hour', CASE WHEN released_by_merge THEN created_at END FROM account_hold
            WHERE org_id = {scope.OrgId} AND id = {id} FOR UPDATE
            """,
            r => new Hold(
                r.GetGuid(0),
                r.GetGuid(1),
                r.GetString(2),
                r.Maybe<long>(3),
                r.Maybe<int>(4),
                r.Maybe<long>(5),
                r.GetString(6),
                r.GetGuid(7),
                r.GetGuid(8),
                r.GetGuid(9),
                r.GetBoolean(10),
                r.IsDBNull(11) ? null : r.Time(11)
            ),
            ct
        );
}
