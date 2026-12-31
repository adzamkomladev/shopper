using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Desktop.Customers;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Sync;

namespace Shopper.Desktop.Selling;

/// <summary>Whose basket it is, and paying with what the shop keeps for them.</summary>
public sealed partial class Counter
{
    /// <summary>A little less than the hour the server keeps what it set aside.</summary>
    private static readonly TimeSpan HoldAge = TimeSpan.FromMinutes(55);

    /// <summary>Puts a customer on the sale, before or after the first scan. Null takes them off.</summary>
    public Task<BasketView> AttachAsync(Cashier cashier, Guid? customerId)
    {
        var (device, server) = clock.Read();
        cashier.Require(Permissions.ReadCustomers, server);
        var at = cashier.Require(Permissions.Sell, server);
        return commands.RunAsync("till.draft.customer", cashier.Actor(device), db =>
        {
            var basket = BasketRows.Open(db, register, cashier.UserId);
            if (basket?.Payments.Any(p => p.OnAccount) == true)
                throw new RuleException("TENDER_ACTIVE", "Take their account or points payment off first.");
            if (customerId is { } chosen && CustomerLookup.One(db, register.OrgId, chosen) is null)
                throw LocalCustomers.Unknown();
            var id = basket?.Id ?? BasketRows.Start(db, register, cashier.UserId, at);
            db.Execute($"UPDATE sale_draft SET customer_id = {customerId} WHERE id = {id}");
            BasketRows.Touch(db, id, at);
            var payload = new JsonObject { ["customerId"] = customerId?.ToString() };
            return (View(db, cashier, at), new LocalAudit(payload, "draft", id));
        });
    }

    /// <summary>What the customer may spend now. Only the server knows: other registers sell to them too.</summary>
    public async Task<AccountView> AccountAsync(Cashier cashier, Guid customerId, CancellationToken ct = default)
    {
        cashier.Require(Permissions.Sell, clock.Read().Server);
        var request = new AccountRequest(cashier.Session.Token, new AccountSession(register.OrgId, cashier.Session.Id));
        return await OnlineAsync(() => client.AccountAsync(customerId, request, ct));
    }

    /// <summary>
    /// Pays on account, or with points. The server sets the amount aside first, under the id the payment will have, so two
    /// tills cannot spend the same money. If the payment then does not go onto the basket, it is freed again.
    /// </summary>
    public async Task<PaymentTaken> PayOnAccountAsync(
        Cashier cashier,
        BasketView basket,
        string kind,
        long amount = 0,
        int points = 0,
        CancellationToken ct = default
    )
    {
        cashier.Require(Permissions.Sell, clock.Read().Server);
        if (basket.Customer is not { } customer)
            throw new RuleException("CUSTOMER_UNKNOWN", "Add the customer to the sale first.");
        if (basket.Payments.Any(p => p.Tender.Kind == kind))
            throw new RuleException("CONFLICT", "The basket already has a payment of that kind. Take it off to change it.");
        await store.ReadAsync(shifts.RequireOpen);
        var id = Guid.CreateVersion7();
        var left = basket.Due(kind).Balance;
        var onAccount = kind == TenderKinds.Credit;
        var meant = Settlement.Meant(amount, left);
        if (onAccount && (meant <= 0 || meant > left))
            throw new RuleException("TENDER_OVERPAID", $"Enter an amount up to {Money.Format(left)}.");
        try
        {
            var hold = await HoldAsync(cashier, id, customer.Id, kind, meant, points, ct);
            var tender = onAccount
                ? new SaleTender(id, kind, meant)
                : new SaleTender(id, kind, hold.Hold.Value ?? 0, Points: points);
            return await PayAsync(cashier, basket, tender, hold.ConfirmedAt);
        }
        catch
        {
            // Also after a lost answer: the server may have set it aside without this till hearing so.
            await ReleaseAsync(cashier, id);
            throw;
        }
    }

    private async Task<HoldReply> HoldAsync(
        Cashier cashier,
        Guid id,
        Guid customerId,
        string kind,
        long amount,
        long points,
        CancellationToken ct
    )
    {
        var onAccount = kind == TenderKinds.Credit;
        var body = new HoldBody(
            id,
            register.OrgId,
            cashier.Session.Id,
            customerId,
            kind,
            onAccount ? amount : null,
            onAccount ? null : (int)points
        );
        var result = await OnlineAsync(() => client.HoldAsync(new(Guid.CreateVersion7(), cashier.Session.Token, body), ct));
        if (result.Hold.Status != "held")
            throw new RuleException(
                "INVALID_PAYMENT",
                "This customer payment is no longer reserved. Remove it and take another payment."
            );
        return result;
    }

    /// <summary>
    /// After an hour the server may give what it set aside to another till, so a basket that stood that long asks for it
    /// again, under the same id.
    /// </summary>
    private async Task<DateTimeOffset> RenewHoldsAsync(Cashier cashier, BasketView basket, DateTimeOffset now)
    {
        if (basket.Customer is not { } customer)
            return now;
        var earliest = now;
        foreach (var old in basket.Payments.Where(p => p.OnAccount))
        {
            if (old.At > earliest)
                earliest = old.At;
            if (now - old.At <= HoldAge)
                continue;
            var (id, kind, amount, points) = (old.Tender.Id, old.Tender.Kind, old.Tender.Amount, old.Tender.Points ?? 0);
            var reply = await HoldAsync(cashier, id, customer.Id, kind, amount, points, CancellationToken.None);
            if (reply.ConfirmedAt is { } held && held > earliest)
                earliest = held;
        }
        return earliest;
    }

    /// <summary>Frees what was set aside. Best effort: the server lets it lapse within the hour anyway.</summary>
    private async Task ReleaseAsync(Cashier cashier, Guid holdId)
    {
        var session = new AccountSession(register.OrgId, cashier.Session.Id);
        try
        {
            await client.ReleaseAsync(holdId, new(Guid.CreateVersion7(), cashier.Session.Token, session));
        }
        catch (Exception missed) when (missed is ServerUnreachable or ServerRefused) { }
    }

    private static async Task<T> OnlineAsync<T>(Func<Task<T>> ask)
    {
        try
        {
            return await ask();
        }
        catch (ServerRefused refused)
        {
            throw new RuleException(refused.Code ?? "REFUSED", refused.Message);
        }
        catch (ServerUnreachable)
        {
            throw new RuleException("OFFLINE", "The shop's server cannot be reached, and this needs it. Take another payment.");
        }
    }
}
