using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Audit;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Sync;

namespace Shopper.Desktop.Selling;

/// <summary>Mobile money: the payer approves on their own phone, so the basket waits for them.</summary>
public sealed partial class Counter
{
    private readonly MomoAnswers _momo = new(register, client, store, commands);

    /// <summary>
    /// Asks a payer for money. It is written down here first and sent second: whatever happens in between, the till knows
    /// it asked. Asking again for the same payment repeats the same request, which charges once.
    /// </summary>
    public async Task<BasketView> AskMomoAsync(
        Cashier cashier,
        BasketView shown,
        long amount,
        string typedPhone,
        string network,
        CancellationToken ct = default
    )
    {
        var phone = CustomerFields.NormalPhone(typedPhone)
            ?? throw new RuleException("MALFORMED", "Enter a Ghana phone number, for example 024 123 4567.");
        if (network is not ("mtn" or "telecel" or "airteltigo"))
            throw new RuleException("MALFORMED", "Choose MTN, Telecel or AT.");
        if (amount <= 0 || amount % Money.Pesewa != 0)
            throw new RuleException("TENDER_INVALID", "Enter an amount above zero, down to the pesewa.");
        var (device, server) = clock.Read();
        cashier.Require(Permissions.TakeMomo, server);
        var at = cashier.Require(Permissions.Sell, server);
        var (request, again) = await commands.RunAsync("till.draft.payment", cashier.Actor(device), db =>
        {
            shifts.RequireOpen(db);
            var basket = RequireOpen(db, cashier, shown);
            var fingerprint = CanonicalJson.Sha256(phone);
            var waiting = basket.Payments.FirstOrDefault(p => p.Waiting);
            var asked = new MomoRequest(amount, phone, network, Guid.CreateVersion7());
            if (waiting is not null)
                asked = Same(db, waiting, asked, fingerprint);
            else
                AddMomo(db, cashier, basket, asked, fingerprint, at);
            var audit = new JsonObject
            {
                ["reference"] = asked.Reference.ToString(),
                ["status"] = MomoStatus.Pending,
                ["amount"] = amount,
            };
            return ((asked, waiting is not null), new LocalAudit(audit, "draft", basket.Id));
        });
        try
        {
            await _momo.KeepAsync(await client.StartMomoAsync(request, cashier.Session.Token, ct));
        }
        catch (ServerRefused refused)
        {
            // A first request that was refused asked nobody for money. A repeated one may have been heard before.
            if (!again)
                await FailAsync(cashier, request, refused.Message);
            throw new RuleException(refused.Code ?? "REFUSED", refused.Message);
        }
        catch (ServerUnreachable)
        {
            throw new RuleException(
                "PAYMENT_UNCONFIRMED",
                "The shop's server did not answer, so the customer may not have been asked. Ask again, or take this payment off."
            );
        }
        return await ReadAsync(cashier);
    }

    /// <summary>Hands on the code the payer read out. The answer comes like any other.</summary>
    public async Task SendMomoCodeAsync(Cashier cashier, string reference, string code, CancellationToken ct = default)
    {
        cashier.Require(Permissions.TakeMomo, clock.Read().Server);
        await _momo.KeepAsync(
            await OnlineAsync(() => client.SendMomoCodeAsync(reference, code.Trim(), cashier.Session.Token, ct))
        );
    }

    /// <summary>Asks the server now, for a cashier who would rather not wait for the signal.</summary>
    public async Task<BasketView> CheckMomoAsync(Cashier cashier, CancellationToken ct = default)
    {
        await _momo.RefreshAsync(ct);
        return await ReadAsync(cashier);
    }

    public Task<List<FreePayment>> FreeMomoAsync(Cashier cashier) =>
        cashier.May(Permissions.TakeMomo)
            ? store.ReadAsync(db => MomoRows.Free(db, register, cashier.UserId))
            : Task.FromResult(new List<FreePayment>());

    /// <summary>Puts a payment that came in for no sale onto this one.</summary>
    public Task<BasketView> UseMomoAsync(Cashier cashier, BasketView shown, string reference)
    {
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.Sell, server);
        cashier.Require(Permissions.TakeMomo, server);
        return commands.RunAsync("till.draft.payment", cashier.Actor(device), db =>
        {
            shifts.RequireOpen(db);
            var basket = RequireOpen(db, cashier, shown);
            var free = MomoRows.Free(db, register, cashier.UserId).Find(p => p.Reference == reference)
                ?? throw new RuleException("PAYMENT_INVALID", "That MoMo payment is not free to use.");
            var tender = Momo(db, basket, free.Amount, reference, free.Network, at);
            BasketRows.Insert(db, register, basket.Id, new BasketPayment(tender, free.Status, free.Phone), at);
            BasketRows.Touch(db, basket.Id, at);
            var audit = new JsonObject
            {
                ["reference"] = reference,
                ["status"] = free.Status,
                ["amount"] = free.Amount,
            };
            return (View(db, cashier, at), new LocalAudit(audit, "draft", basket.Id));
        });
    }

    private void AddMomo(
        SqliteConnection db,
        Cashier cashier,
        StoredBasket basket,
        MomoRequest asked,
        string fingerprint,
        DateTimeOffset at
    )
    {
        var tender = Momo(db, basket, asked.Amount, asked.Reference.ToString()!, asked.Network, at);
        var shown = $"******{asked.Phone[^4..]}";
        MomoRows.Start(db, register, cashier.UserId, asked, (shown, fingerprint), at);
        BasketRows.Insert(db, register, basket.Id, new BasketPayment(tender, MomoStatus.Pending, shown), at);
        BasketRows.Touch(db, basket.Id, at);
    }

    /// <summary>A weighed basket of 34.608 is asked for as 34.61, and the payment settles what is left exactly.</summary>
    private SaleTender Momo(
        SqliteConnection db,
        StoredBasket basket,
        long amount,
        string reference,
        string network,
        DateTimeOffset at
    )
    {
        var references = catalogue.References(db);
        var quote = Quoting.Basket(references, register.BranchId, at, basket.Lines);
        var left = SaleBuilder.TrySettle(quote, basket.Tenders, references.Settings.CashRounding).Balance;
        var meant = Settlement.Meant(amount, left);
        return meant <= left
            ? new SaleTender(Guid.CreateVersion7(), TenderKinds.Momo, meant, reference, Network: network)
            : throw new RuleException("TENDER_OVERPAID", $"Only {Money.Format(left)} is left to pay.");
    }

    private MomoRequest Same(SqliteConnection db, BasketPayment waiting, MomoRequest asked, string fingerprint)
    {
        var reference = waiting.Tender.Reference!;
        var known = MomoRows.One(db, register.OrgId, reference);
        var same =
            (known?.Amount, known?.Network) == (asked.Amount, asked.Network)
            && MomoRows.Fingerprint(db, register.OrgId, reference) == fingerprint;
        return same
            ? asked with
            {
                Reference = Guid.Parse(reference),
            }
            : throw new RuleException("DRAFT_BUSY", "A MoMo payment is already waiting. Take it off before asking another.");
    }

    private Task FailAsync(Cashier cashier, MomoRequest request, string reason)
    {
        var (device, server) = clock.Read();
        return commands.RunAsync("till.payment.updated", cashier.Actor(device), db =>
        {
            var reference = request.Reference.ToString()!;
            var view = new MomoView(reference, request.Amount, "", request.Network, MomoStatus.Failed, reason);
            MomoRows.Update(db, register.OrgId, view, server);
            db.Execute($"DELETE FROM sale_draft_tender WHERE org_id = {register.OrgId} AND reference = {reference}");
            return (0, new LocalAudit(new JsonObject { ["reference"] = reference, ["status"] = MomoStatus.Failed }));
        });
    }
}
