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
using Shopper.Sync;

namespace Shopper.Desktop.Customers;

/// <summary>What a customer takes away after paying onto their account.</summary>
public sealed record AccountSlip(Guid Id, DateTimeOffset At, string Customer, string Method, long Amount, string? Reference);

/// <summary>Money a customer pays onto their account. Cash works offline: the drawer has it, and the account hears later.</summary>
public sealed class AccountDesk(RegisterFile register, LocalCommands commands, Shifts shifts, ShopClient client, TillClock clock)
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
        if (amount is <= 0 or > Money.Max)
            throw new RuleException("AMOUNT_INVALID", "Enter an amount above zero.");
        if (method is not (TenderKinds.Cash or TenderKinds.Momo))
            throw new RuleException("TENDER_INVALID", "An account is paid in cash or by MoMo.");
        if (method == TenderKinds.Momo && trace is null or { Length: > 100 })
            throw new RuleException("TENDER_INVALID", "Enter the MoMo transaction id from the customer's message.");
        var kept = method == TenderKinds.Momo ? trace : null;
        var id = Guid.CreateVersion7();
        var actor = cashier.Actor(device);
        var command = kept is null ? "till.account.payment" : "till.account.payment.reserve";
        var (slip, recorded) = await commands.RunAsync(command, actor, db =>
        {
            var shift = shifts.RequireOpen(db);
            var customer = CustomerLookup.One(db, register.OrgId, customerId) ?? throw LocalCustomers.Unknown();
            if (kept is not null && Used(db, kept))
                throw new RuleException("REFERENCE_USED", "That MoMo transaction is already on an account.");
            var payment = new AccountPaymentEvent(
                AccountPaymentEvent.Version,
                AccountPaymentEvent.Recorded,
                new(register.OrgId, cashier.Session.Id, at, id, customerId, shift.Id, method, amount, kept)
            );
            // Give the foreground request its turn. After a power cut, sync sends the very same id.
            long? retry = kept is null ? null : (DateTimeOffset.UtcNow + ShopClient.RequestTimeout).ToUnixTimeMilliseconds();
            var payload = JsonSerializer.Serialize(payment, ContractsJson.Default.AccountPaymentEvent);
            db.Execute(
                $"""
                INSERT INTO account_payment (id, org_id, device_id, shift_id, customer_id, method, amount, payload, session_id,
                  created_at, next_attempt_at)
                VALUES ({id}, {register.OrgId}, {register.DeviceId}, {shift.Id}, {customerId}, {method}, {amount},
                  {payload}, {cashier.Session.Id}, {at}, {retry})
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
            var paper = new AccountSlip(id, at, customer.Name, method, amount, kept);
            return ((paper, payment), new LocalAudit(audit, "account_payment", id));
        });
        if (kept is null)
            return slip;
        bool accepted;
        try
        {
            accepted = await AskAsync(cashier, recorded, ct);
        }
        catch (RuleException refused)
        {
            await commands.RunAsync("till.account.payment.refused", actor, db =>
            {
                db.Execute($"DELETE FROM account_payment WHERE org_id = {register.OrgId} AND id = {id}");
                return (0, new LocalAudit(new JsonObject { ["code"] = refused.Code }, "account_payment", id));
            });
            throw;
        }
        await commands.RunAsync(accepted ? "till.account.payment" : "till.account.payment.pending", actor, db =>
        {
            DateTimeOffset? confirmed = accepted ? at : null;
            db.Execute(
                $"""
                UPDATE account_payment SET accepted_at = coalesce(accepted_at, {confirmed}), next_attempt_at = NULL
                WHERE org_id = {register.OrgId} AND id = {id}
                """
            );
            return (0, new LocalAudit(new JsonObject { ["paymentId"] = id.ToString() }, "account_payment", id));
        });
        return accepted
            ? slip
            : throw new RuleException(
                "PAYMENT_UNCONFIRMED",
                "The transfer is waiting for confirmation. Do not take payment again. Check the account after sync."
            );
    }

    /// <returns>Whether the server has it. False when its answer was lost: it is sent again under the same id.</returns>
    private async Task<bool> AskAsync(Cashier cashier, AccountPaymentEvent recorded, CancellationToken ct)
    {
        try
        {
            var reply = await client.SendAccountPaymentAsync(new(recorded.Payment.Id, cashier.Session.Token, recorded), ct);
            return reply.Rejected is { } no ? throw new RuleException(no.Code, no.Message) : true;
        }
        catch (ServerRefused refused)
        {
            throw new RuleException(refused.Code ?? "REFUSED", refused.Message);
        }
        catch (ServerUnreachable silent) when (!silent.Sent)
        {
            throw new RuleException(
                "OFFLINE",
                "The shop's server cannot be reached, and it has to check a MoMo payment. Take cash."
            );
        }
        catch (Exception silent) when (silent is ServerUnreachable or OperationCanceledException)
        {
            return false;
        }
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
