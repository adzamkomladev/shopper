using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Selling;

/// <summary>The open basket, priced now, with what has been paid towards it.</summary>
/// <param name="Touched">The line the last change was about, so the screen can point at it.</param>
public sealed record BasketView(
    int Revision,
    Quote Quote,
    IReadOnlyList<SaleTender> Tenders,
    string Rounding,
    Guid? Touched = null
)
{
    public static readonly BasketView Empty = new(0, new Quote([], SaleTotals.Zero), [], Settlement.NoRounding);

    /// <summary>What is left to pay. Cash rounds to what coins can give, so it may differ by a few pesewas.</summary>
    public Settlement Due(string kind) => Settlement.Of(Quote.Totals.Gross, Tenders, Rounding, kind == TenderKinds.Cash);
}

/// <summary>Either the basket with what is still to pay, or the finished sale.</summary>
public sealed record PaymentTaken(BasketView Basket, ReceiptDocument? Receipt);

/// <summary>Everything a cashier does to a basket. It is all local: the shop's connection plays no part in selling.</summary>
public sealed partial class Counter(
    RegisterFile register,
    LocalStore store,
    LocalCommands commands,
    LocalCatalogue catalogue,
    Shifts shifts,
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
    /// <param name="revision">The basket the cashier was looking at: a scan that slipped in since is shown first.</param>
    public Task<PaymentTaken> PayAsync(Cashier cashier, int revision, SaleTender tender)
    {
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.Sell, server);
        return commands.RunAsync(cashier.Actor(device), db =>
        {
            var shift = shifts.RequireOpen(db);
            var basket = BasketRows.Open(db, register, cashier.UserId);
            if (basket is null || basket.Revision != revision)
                throw new RuleException("BASKET_CHANGED", "The basket changed. Check it and take the payment again.");
            var references = catalogue.References(db);
            var quote = Quoting.Basket(references, register.BranchId, at, basket.Lines);
            if (basket.Lines.Any(l => l.Discount > 0))
                cashier.Require(Permissions.Discount, server);
            List<SaleTender> tenders = [.. basket.Tenders, tender];
            var paid = SaleBuilder.TrySettle(quote, tenders, references.Settings.CashRounding);
            if (paid.Balance > 0)
            {
                BasketRows.Insert(db, register, basket.Id, tender, at);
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
                at
            );
            var receipt = SaleRows.Record(db, register, cashier, shift, sale, references.Settings.Tin);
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
        Func<SqliteConnection, DateTimeOffset, List<DraftLine>, (Guid? Touched, JsonObject Payload)> edit
    )
    {
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.Sell, server);
        return commands.RunAsync(command, cashier.Actor(device), db =>
        {
            var basket = BasketRows.Open(db, register, cashier.UserId);
            var id = basket?.Id ?? BasketRows.Start(db, register, cashier.UserId, at);
            List<DraftLine> lines = [.. basket?.Lines ?? []];
            var (touched, payload) = edit(db, at, lines);
            BasketRows.Save(db, register, id, lines);
            BasketRows.Touch(db, id, at);
            var view = View(db, cashier, at) with { Touched = touched };
            // Refuses a change that would leave more paid by card than the basket now costs.
            _ = view.Due(TenderKinds.Card);
            payload["revision"] = view.Revision;
            return (view, new LocalAudit(payload, "draft", id));
        });
    }

    private BasketView View(SqliteConnection db, Cashier cashier, DateTimeOffset at)
    {
        var references = catalogue.References(db);
        var rounding = references.Settings.CashRounding;
        return BasketRows.Open(db, register, cashier.UserId) is { } basket
            ? new BasketView(
                basket.Revision,
                Quoting.Basket(references, register.BranchId, at, basket.Lines),
                basket.Tenders,
                rounding
            )
            : BasketView.Empty with
            {
                Rounding = rounding,
            };
    }
}
