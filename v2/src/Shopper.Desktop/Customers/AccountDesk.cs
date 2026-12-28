using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Customers;

/// <summary>What a customer takes away after paying onto their account.</summary>
public sealed record AccountSlip(Guid Id, DateTimeOffset At, string Customer, string Method, long Amount, string? Reference);

/// <summary>Money a customer pays onto their account. Cash works offline: the drawer has it, and the account hears later.</summary>
public sealed class AccountDesk(
    RegisterFile register,
    LocalStore store,
    LocalCommands commands,
    Shifts shifts,
    Counter counter,
    TillClock clock
)
{
    /// <param name="reference">The MoMo transaction id. Money that is not in the drawer has to be traceable.</param>
    public async Task<AccountSlip> TakeAsync(
        Cashier cashier,
        Guid customerId,
        string method,
        long amount,
        string? reference = null,
        CancellationToken ct = default
    )
    {
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.Sell, server);
        var trace = reference?.Trim() is { Length: > 0 } typed ? typed : null;
        if (amount is <= 0 or > Money.Max || amount % Money.Pesewa != 0)
            throw new RuleException("AMOUNT_INVALID", "Enter an amount above zero, down to the pesewa.");
        if (method is not (TenderKinds.Cash or TenderKinds.Momo))
            throw new RuleException("TENDER_INVALID", "An account is paid in cash or by MoMo.");
        if (method == TenderKinds.Momo && trace is null or { Length: > 100 })
            throw new RuleException("TENDER_INVALID", "Enter the MoMo transaction id from the customer's message.");
        await store.ReadAsync(shifts.RequireOpen);
        // A MoMo payment is only as good as the shop's record of it, so the server has to be there to take it.
        if (method == TenderKinds.Momo)
            await counter.AccountAsync(cashier, customerId, ct);
        return await commands.RunAsync("till.account.payment", cashier.Actor(device), db =>
        {
            var shift = shifts.RequireOpen(db);
            if (method == TenderKinds.Momo && Used(db, trace!))
                throw new RuleException("REFERENCE_USED", "That MoMo transaction is already on an account.");
            var customer = CustomerLookup.One(db, register.OrgId, customerId) ?? throw LocalCustomers.Unknown();
            var id = Guid.CreateVersion7();
            var kept = method == TenderKinds.Momo ? trace : null;
            var payment = new AccountPayment(
                register.OrgId,
                cashier.Session.Id,
                at,
                id,
                customerId,
                shift.Id,
                method,
                amount,
                kept
            );
            var recorded = new AccountPaymentEvent(AccountPaymentEvent.Version, AccountPaymentEvent.Recorded, payment);
            db.Execute(
                $"""
                INSERT INTO account_payment (id, org_id, device_id, shift_id, customer_id, method, amount, payload, session_id,
                  created_at)
                VALUES ({id}, {register.OrgId}, {register.DeviceId}, {shift.Id}, {customerId}, {method}, {amount},
                  {JsonSerializer.Serialize(recorded, ContractsJson.Default.AccountPaymentEvent)}, {cashier.Session.Id}, {at})
                """
            );
            var audit = new JsonObject
            {
                ["paymentId"] = id.ToString(),
                ["customerId"] = customerId.ToString(),
                ["shiftId"] = shift.Id.ToString(),
                ["method"] = method,
                ["amount"] = amount,
            };
            var slip = new AccountSlip(id, at, customer.Name, method, amount, kept);
            return (slip, new LocalAudit(audit, "account_payment", id));
        });
    }

    private bool Used(SqliteConnection db, string reference) =>
        db.First(
            $"""
            SELECT EXISTS (SELECT 1 FROM account_payment WHERE org_id = {register.OrgId}
              AND lower(json_extract(payload, '$.payment.reference')) = lower({reference}))
            """,
            r => r.GetBoolean(0)
        );
}
