using System.Text.Json.Serialization;
using Shopper.Domain.Sales;

namespace Shopper.Domain.Shifts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShiftMovement(string Kind, long Amount, string? Reason, Guid ActorId, DateTimeOffset At)
{
    public const string Drop = "drop";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShiftCashier(Guid UserId, string? Name);

/// <summary>The last link of the till's audit chain before the close wrote its own.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ShiftAnchor(long Seq, string Hash);

/// <summary>A closed shift as v1 stores and sends it: the takings, the count, and how far apart they were.</summary>
/// <param name="Account">Only the oldest reports leave it out, and it was all zero then.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ZReport(
    string Kind,
    Guid ShiftId,
    Guid StoreId,
    Guid BranchId,
    Guid DeviceId,
    string? RegisterName,
    DateTimeOffset OpenedAt,
    Guid OpenedBy,
    DateTimeOffset At,
    ShiftSales Sales,
    ShiftRefunds Refunds,
    List<ShiftTender> Tenders,
    ShiftCash Cash,
    List<ShiftMovement> Movements,
    List<ShiftCashier> Cashiers,
    string AppVersion,
    DrawerCount Declared,
    List<TenderVariance> Variances,
    long Threshold,
    Guid? ApproverId,
    DateTimeOffset ClosedAt,
    Guid ClosedBy,
    ShiftAnchor Anchor,
    ShiftAccount? Account = null
)
{
    public const string Closed = "z";

    private static readonly string[] Kinds = [TenderKinds.Cash, TenderKinds.Card, TenderKinds.Momo];

    [JsonIgnore]
    public ShiftAccount OnAccount => Account ?? new(0, new(0, 0), 0, 0, 0);

    /// <summary>Repeats the report's own arithmetic. The sale uploads may still be pending at this point.</summary>
    public void Check()
    {
        try
        {
            CheckAmounts();
        }
        catch (OverflowException)
        {
            throw Wrong("amounts");
        }
        if (ApproverId is null && Variances.Any(v => Math.Abs(v.Variance) > Threshold))
            throw new RuleException("APPROVAL_REQUIRED", "A manager has to approve a difference over the limit.");
    }

    private void CheckAmounts()
    {
        var account = OnAccount;
        long[] amounts =
        [
            Cash.Float,
            Threshold,
            account.Sales,
            account.Payments.Cash,
            account.Payments.Momo,
            account.Refunds,
            account.Points,
            account.PointsValue,
            Sales.Count,
            Refunds.Count,
            Anchor.Seq,
            .. Tenders.SelectMany(t => new[] { t.Sales, t.Refunds }),
        ];
        if (
            amounts.Any(a => a is < 0 or > Money.Max)
            || !DrawerCount.Pesewas(Declared.Card)
            || !DrawerCount.Pesewas(Declared.Momo)
        )
            throw Wrong("amounts");
        if (
            Movements.Any(m =>
                m.Kind switch
                {
                    ShiftMovement.Drop => m.Amount <= 0,
                    "no_sale" => m.Amount != 0 || string.IsNullOrWhiteSpace(m.Reason),
                    _ => true,
                }
            )
        )
            throw Wrong("movements");
        var dropped = Money.Sum(Movements.Select(m => m.Amount));
        if (dropped != Cash.Drops)
            throw Wrong("drops");
        if (Cash.Expected != Money.Sum([Cash.Float, Cash.Sales, -Cash.Refunds, account.Payments.Cash, -dropped]))
            throw Wrong("expected cash");
        if (!Tenders.Select(t => t.Tender).SequenceEqual(Kinds) || !Variances.Select(v => v.Tender).SequenceEqual(Kinds))
            throw Wrong("payments");
        if (Tenders[0] is var drawer && (drawer.Sales != Cash.Sales || drawer.Refunds != Cash.Refunds))
            throw Wrong("cash");
        if (Tenders.Any(t => t.Expected != (t == drawer ? Cash.Expected : Money.Subtract(t.Sales, t.Refunds))))
            throw Wrong("payments");
        if (DrawerCount.Worth(Declared.Counts) != Declared.Cash)
            throw Wrong("count");
        long[] declared = [Declared.Cash, Declared.Card, Declared.Momo];
        foreach (var (i, row) in Variances.Index())
            if (
                row.Expected != Tenders[i].Expected
                || row.Declared != declared[i]
                || row.Variance != Money.Subtract(row.Declared, row.Expected)
            )
                throw Wrong("differences");
    }

    private static RuleException Wrong(string what) => new("SHIFT_MISMATCH", $"The shift's {what} do not add up.");
}
