using Shopper.Contracts;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Sync;

namespace Shopper.Desktop.Returns;

/// <param name="Here">Made on this till, so it can be returned offline. Any other sale needs the server.</param>
/// <param name="Seen">How many refunds this till had made of it, so one made since is noticed.</param>
/// <param name="NeedsManager">The shop's rules want a manager's PIN for it.</param>
/// <param name="MomoLeft">What its MoMo payments still hold, as far as this till knows.</param>
/// <param name="Unanswered">A return of it that the server may have taken. It is finished before another is made.</param>
public sealed record FoundSale(SoldSale Sold, bool Here, int Seen, bool NeedsManager, long MomoLeft, RefundSnapshot? Unanswered);

/// <param name="Id">Chosen by the screen, so pressing twice returns once.</param>
/// <param name="CardReference">From the card machine's refund slip.</param>
public sealed record ReturnOrder(
    Guid Id,
    IReadOnlyList<ReturnedLine> Lines,
    string Method,
    string Reason,
    string? CardReference = null,
    Guid? ManagerId = null,
    string? Pin = null
);

/// <summary>Takes goods back. A sale made here works offline; one from another register is decided by the server first.</summary>
public sealed partial class ReturnDesk(
    RegisterFile register,
    ShopClient client,
    LocalStore store,
    LocalCommands commands,
    LocalCatalogue catalogue,
    Shifts shifts,
    Approvals approvals,
    TillClock clock,
    string appVersion
)
{
    public Task<List<PastSale>> ListAsync(string typed = "") => store.ReadAsync(db => PastSales.List(db, register, typed));

    public Task<ReceiptDocument?> ReceiptAsync(Guid id) => store.ReadAsync(db => PastSales.Receipt(db, register, id));

    public Task<List<RefundSnapshot>> RefundsAsync(Guid saleId) =>
        store.ReadAsync(db => PastSales.RefundsOf(db, register, saleId));

    /// <summary>Finds a sale by the number on its receipt: here, or on any of the store's registers.</summary>
    public async Task<FoundSale> FindAsync(string receiptNumber, CancellationToken ct = default)
    {
        var number = receiptNumber.Trim().ToUpperInvariant();
        if (number.Length == 0)
            throw new RuleException("SALE_UNKNOWN", "Type the number printed on the receipt.");
        var id = await store.ReadAsync(db => PastSales.ByReceipt(db, register, number));
        if (id is { } here)
            return await OpenAsync(here, ct);
        try
        {
            return await JudgeAsync(await client.SaleAsync(number, ct), false, 0);
        }
        catch (ServerRefused refused)
        {
            throw new RuleException(
                "SALE_UNKNOWN",
                refused.Status == 404 ? $"No sale has receipt number {number}." : refused.Message
            );
        }
        catch (ServerUnreachable)
        {
            throw new RuleException(
                "OFFLINE",
                "This sale was not made on this till, and the shop's server cannot be reached to find it."
            );
        }
    }

    /// <summary>A sale made on this till, with refunds other registers made of it when the server can say.</summary>
    public async Task<FoundSale> OpenAsync(Guid saleId, CancellationToken ct = default)
    {
        var (sold, seen, sent) = await store.ReadAsync(db =>
            (
                PastSales.One(db, register, catalogue, saleId)
                    ?? throw new RuleException("SALE_UNKNOWN", "This sale is not on this till."),
                PastSales.RefundsOf(db, register, saleId).Count,
                PastSales.Sent(db, register, saleId)
            )
        );
        // The server knows more than this till only once it has everything this till did. The paper stays as it was printed.
        if (sent && sold.Sale.ReceiptNumber is { } number && await ElsewhereAsync(number, ct) is { } known)
            sold = known with { Receipt = sold.Receipt ?? known.Receipt };
        return await JudgeAsync(sold, true, seen);
    }

    /// <summary>The same sale, judged by the rules and the time as they are now.</summary>
    public Task<FoundSale> AgainAsync(FoundSale found) => JudgeAsync(found.Sold, found.Here, found.Seen);

    /// <summary>What the return would pay back. Nothing is written, and it is worked out again when it is made.</summary>
    public async Task<RefundSnapshot> PreviewAsync(
        Cashier cashier,
        FoundSale found,
        IReadOnlyList<ReturnedLine> lines,
        string method
    )
    {
        var unfinished = new ReturnOrder(Guid.CreateVersion7(), lines, method, "preview", "preview");
        var rounding = await store.ReadAsync(db => catalogue.References(db).Settings.CashRounding);
        return Build(cashier, found, unfinished, null, null, rounding).Refund;
    }

    /// <summary>Whether the till knows a MoMo wallet to pay back to.</summary>
    public static bool PaidByMomo(SoldSale sold) => sold.Sale.Tenders.Any(t => t.Kind == TenderKinds.Momo);

    private async Task<SoldSale?> ElsewhereAsync(string number, CancellationToken ct)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            return await client.SaleAsync(number, patience.Token);
        }
        catch (Exception missed) when (missed is ServerRefused or ServerUnreachable or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    private Task<FoundSale> JudgeAsync(SoldSale sold, bool here, int seen) =>
        store.ReadAsync(db =>
        {
            var back = PastSales.RefundsOf(db, register, sold.Sale.Id).Where(r => r.Tender.Kind == TenderKinds.Momo);
            var paid = Money.Sum(sold.Sale.Tenders.Where(t => t.Kind == TenderKinds.Momo).Select(t => t.Amount));
            return new FoundSale(
                sold,
                here,
                seen,
                RegisterSettings.Read(db, register).Returns.NeedsManager(sold, clock.Read().Server),
                Money.Subtract(paid, Money.Sum(back.Select(r => r.Total))),
                Attempt(db, sold.Sale.Id)?.Refund
            );
        });

    private RefundEvent Build(
        Cashier cashier,
        FoundSale found,
        ReturnOrder order,
        Guid? approver,
        string? number,
        string rounding
    )
    {
        var sold = found.Sold;
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.RequestRefund, server);
        var reference = order.Method switch
        {
            TenderKinds.Card => order.CardReference?.Trim() ?? "",
            // Back to the wallet that paid. Without one there is nobody to send it to.
            TenderKinds.Momo => sold.Sale.Tenders.FirstOrDefault(t => t.Kind == TenderKinds.Momo)?.Reference
                ?? throw new RuleException("TENDER_INVALID", "This sale was not paid by MoMo. Refund it another way."),
            _ => null,
        };
        var stamp = new RefundStamp(
            order.Id,
            register.OrgId,
            register.DeviceId,
            register.StoreId,
            register.BranchId,
            cashier.UserId,
            cashier.Session.Id,
            appVersion,
            device,
            (long)(device - at).TotalMilliseconds,
            number
        );
        var made = RefundBuilder.Build(sold, order.Lines, new(order.Method, reference), order.Reason, approver, stamp, rounding);
        return order.Method != TenderKinds.Momo || made.Refund.Total <= found.MomoLeft
            ? made
            : throw new RuleException(
                "REFUND_EXCEEDS_TENDER",
                $"MoMo paid {Money.Format(Math.Max(0, found.MomoLeft))} of what is left. Refund this another way."
            );
    }
}
