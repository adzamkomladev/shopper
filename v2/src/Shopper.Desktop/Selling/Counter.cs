using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Customers;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;
using Shopper.Sync;

namespace Shopper.Desktop.Selling;

/// <summary>
/// Everything a cashier does to a basket. It is local: only paying on account, with points or by MoMo asks the server.
/// </summary>
public sealed partial class Counter(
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
    public Task<BasketView> ReadAsync(Cashier cashier) => store.ReadAsync(db => View(db, cashier, clock.Read().Server));

    public Task<IReadOnlyList<FoundProduct>> SearchAsync(string typed) =>
        store.ReadAsync(db => catalogue.Search(db, typed, clock.Read().Server));

    public Task<BasketView> ScanAsync(Cashier cashier, string code) =>
        AddAsync(cashier, (db, at) => catalogue.Resolve(db, code.Trim(), at));

    public Task<BasketView> AddAsync(Cashier cashier, Guid productId) =>
        AddAsync(cashier, (_, _) => new DraftLine(Guid.CreateVersion7(), productId, Quantity.One));

    public Task<BasketView> SetQuantityAsync(Cashier cashier, Guid lineId, long thousandths) =>
        EditAsync(cashier, "till.draft.quantity", (db, _, lines) =>
        {
            var products = catalogue.References(db).Products;
            BasketRules.SetQuantity(lines, lineId, thousandths, id => products.GetValueOrDefault(id)?.BaseUnit);
            return (lineId, new JsonObject { ["lineId"] = lineId.ToString(), ["quantityThousandths"] = thousandths });
        });

    public Task<BasketView> RemoveAsync(Cashier cashier, Guid lineId) => EditAsync(cashier, "till.draft.remove", (_, _, lines) =>
        {
            lines.RemoveAll(l => l.Id == lineId);
            return (null, new JsonObject { ["lineId"] = lineId.ToString() });
        });

    /// <summary>Takes a payment. The one that covers the total completes the sale in the same transaction.</summary>
    /// <param name="shown">The basket the cashier was looking at: a scan that slipped in since is shown first.</param>
    /// <param name="tender">Null finishes a basket that MoMo has covered by now.</param>
    public Task<PaymentTaken> PayAsync(Cashier cashier, BasketView shown, SaleTender? tender) =>
        PayAsync(cashier, shown, tender, null);

    private async Task<PaymentTaken> PayAsync(Cashier cashier, BasketView shown, SaleTender? tender, DateTimeOffset? confirmed)
    {
        var now = cashier.Require(Permissions.Sell, clock.Read().Server);
        // A delayed upload after a merge must still date the sale inside the renewed reservation.
        var earliest = await RenewHoldsAsync(cashier, shown, confirmed > now ? confirmed.Value : now);
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.Sell, server < earliest ? earliest : server);
        return await commands.RunAsync(cashier.Actor(device), db =>
        {
            var shift = shifts.RequireOpen(db);
            var basket = RequireOpen(db, cashier, shown);
            var references = catalogue.References(db);
            var quote = Quoting.Basket(references, register.BranchId, at, basket.Lines);
            if (basket.Lines.Any(l => l.Discount > 0))
                cashier.Require(Permissions.Discount, server);
            if (basket.Lines.Any(l => l.Override is { ApproverId: null }))
                cashier.Require(Permissions.OverridePrice, server);
            var tenders = basket.Tenders;
            if (tender is not null)
                tenders.Add(tender);
            var paid = SaleBuilder.TrySettle(quote, tenders, references.Settings.CashRounding);
            if (tender is null && (basket.Waiting || paid.Balance > 0))
                throw new RuleException("PAYMENT_UNCONFIRMED", "The basket is not paid in full yet.");
            if (tender is not null && (basket.Waiting || paid.Balance > 0))
            {
                BasketRows.Insert(db, register, basket.Id, new BasketPayment(tender, BasketPayment.Applied), at);
                BasketRows.Touch(db, basket.Id, at);
                var part = new JsonObject { ["kind"] = tender.Kind, ["amount"] = tender.Amount };
                var view = View(db, cashier, at);
                return (new PaymentTaken(view, null), "till.draft.tender.add", new LocalAudit(part, "draft", basket.Id));
            }
            var sale = SaleBuilder.Build(
                Guid.CreateVersion7(),
                cashier.On(register, appVersion),
                quote,
                paid,
                tenders,
                ReceiptNumbers.Take(db, register),
                device,
                at,
                CustomerOf(db, basket)?.OnSale()
            );
            var phones = basket.Payments.Where(p => p.Phone is not null).ToDictionary(p => p.Tender.Id, p => p.Phone!);
            var receipt = SaleRows.Record(db, register, cashier, shift, sale, references.Settings.Tin, phones);
            MomoRows.Use(db, register.OrgId, sale.Sale);
            BasketRows.Delete(db, basket.Id);
            var payload = new JsonObject { ["saleId"] = sale.Sale.Id.ToString(), ["lineCount"] = sale.Sale.Lines.Count };
            var empty = View(db, cashier, at);
            return (new PaymentTaken(empty, receipt), "sale.complete", new LocalAudit(payload, "sale", sale.Sale.Id));
        });
    }

    private Task<BasketView> AddAsync(Cashier cashier, Func<SqliteConnection, DateTimeOffset, DraftLine> find) =>
        EditAsync(cashier, "till.draft.add", (db, at, lines) =>
        {
            var added = find(db, at);
            // Refuses what cannot be sold before it reaches the basket.
            Quoting.Line(catalogue.References(db), register.BranchId, at, added);
            var payload = new JsonObject
            {
                ["productId"] = added.ProductId.ToString(),
                ["quantityThousandths"] = added.QuantityThousandths,
            };
            return (BasketRules.Add(lines, added), payload);
        });

    private Task<BasketView> EditAsync(
        Cashier cashier,
        string command,
        Func<SqliteConnection, DateTimeOffset, List<DraftLine>, (Guid? Touched, JsonObject Payload)> edit,
        Guid? approver = null
    )
    {
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.Sell, server);
        return commands.RunAsync(command, cashier.Actor(device), db =>
        {
            var basket = BasketRows.Open(db, register, cashier.UserId);
            var id = basket?.Id ?? BasketRows.Start(db, register, cashier.UserId, at);
            List<DraftLine> lines = [.. basket?.Lines ?? []];
            var overpaid = basket is { Payments.Count: > 0 } ? View(db, cashier, at).Overpaid : 0;
            var (touched, payload) = edit(db, at, lines);
            BasketRows.Save(db, register, id, lines);
            BasketRows.Touch(db, id, at);
            var view = View(db, cashier, at) with { Touched = touched };
            if (view.Overpaid > overpaid)
                throw new RuleException("TENDER_OVERPAID", "More than that is already paid. Take a payment off first.");
            payload["revision"] = view.Revision;
            return (view, new LocalAudit(payload, "draft", id, approver));
        });
    }

    private BasketView View(SqliteConnection db, Cashier cashier, DateTimeOffset at)
    {
        var references = catalogue.References(db);
        var rounding = references.Settings.CashRounding;
        return BasketRows.Open(db, register, cashier.UserId) is { } basket
            ? new BasketView(
                basket.Id,
                basket.Revision,
                Quoting.Basket(references, register.BranchId, at, basket.Lines),
                basket.Payments,
                rounding,
                basket.CustomerId is { } id ? CustomerLookup.One(db, register.OrgId, id) : null
            )
            : BasketView.Empty with
            {
                Rounding = rounding,
            };
    }

    private StoredBasket RequireOpen(SqliteConnection db, Cashier cashier, BasketView shown) =>
        BasketRows.Open(db, register, cashier.UserId) is { } basket && (basket.Id, basket.Revision) == (shown.Id, shown.Revision)
            ? basket
            : throw new RuleException("BASKET_CHANGED", "The basket changed. Check it and take the payment again.");

    private LocalCustomer? CustomerOf(SqliteConnection db, StoredBasket basket) =>
        basket.CustomerId is { } id ? CustomerLookup.One(db, register.OrgId, id) ?? throw LocalCustomers.Unknown() : null;
}
