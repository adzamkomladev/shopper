using System.Text.Json.Nodes;
using Shopper.Application.Access;
using Shopper.Application.Ledger;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Customers;
using Shopper.Domain.Ledger;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

/// <summary>Money customers pay onto their account. Paying more than is owed leaves a deposit they can spend.</summary>
public sealed class AccountPayments(CommandRunner commands)
{
    private const string Command = "customer.payment";

    /// <summary>One payment from a till's drawer, dated when it was taken. Sending it again changes nothing.</summary>
    public Task<AcceptedAccountPayment> AcceptAsync(
        RegisterScope register,
        AccountPaymentEvent upload,
        string proof,
        string appVersion,
        CancellationToken ct
    )
    {
        var payment = upload.Payment;
        var momoWithoutReference = payment.Method == TenderKinds.Momo && string.IsNullOrWhiteSpace(payment.Reference);
        if (
            upload is not { V: AccountPaymentEvent.Version, Type: AccountPaymentEvent.Recorded }
            || payment.Method is not (TenderKinds.Cash or TenderKinds.Momo)
            || payment.Reference?.Length > 100
            || momoWithoutReference
        )
            throw new RuleException("INVALID_EVENT", "Invalid account payment");
        var now = DateTimeOffset.UtcNow;
        var at = IsoTime.Truncate(payment.OccurredAt < now ? payment.OccurredAt : now);
        return commands.RunAsync(
            Command,
            register.Context(appVersion) with
            {
                DeviceTime = payment.OccurredAt,
            },
            async scope =>
            {
                var claimed = (payment.OrgId, payment.SessionId);
                await CashierSessions.RequireAsync(scope, register, claimed, proof, Permissions.Sell, at, ct);
                return await RecordAsync(
                    scope,
                    new Entry(payment.Id, payment.CustomerId, payment.Method, payment.Amount, at),
                    payment,
                    ct
                );
            },
            ct
        );
    }

    /// <summary>A payment taken in the back office or at the browser checkout.</summary>
    public Task<AcceptedAccountPayment> RecordAsync(
        CommandContext context,
        Guid id,
        Guid customerId,
        string method,
        long amount,
        CancellationToken ct
    ) =>
        method is TenderKinds.Cash or TenderKinds.Card or TenderKinds.Momo
            ? commands.RunAsync(
                Command,
                context,
                scope =>
                    RecordAsync(
                        scope,
                        new Entry(id, customerId, method, amount, IsoTime.Truncate(DateTimeOffset.UtcNow)),
                        null,
                        ct
                    ),
                ct
            )
            : throw new RuleException("PAYMENT_INVALID", "Choose how they paid.");

    private sealed record Entry(Guid Id, Guid CustomerId, string Method, long Amount, DateTimeOffset At);

    private static async Task<Outcome<AcceptedAccountPayment>> RecordAsync(
        CommandScope scope,
        Entry entry,
        AccountPayment? till,
        CancellationToken ct
    )
    {
        if (entry.Amount is <= 0 or > Money.Max)
            throw new RuleException("PAYMENT_INVALID", "Enter an amount above zero.");
        var payer = await PayerAsync(scope, entry.CustomerId, ct);
        var saved = await scope.Db.FirstAsync(
            $"SELECT customer_id, kind, amount, method FROM credit_entry WHERE org_id = {scope.OrgId} AND id = {entry.Id}",
            r => (Customer: r.GetGuid(0), Kind: r.GetString(1), Amount: r.GetInt64(2), Method: r.Text(3)),
            ct
        );
        if (saved.Kind is not null)
            return saved == (payer.Id, "payment", -entry.Amount, entry.Method)
                ? new Outcome<AcceptedAccountPayment>(new AcceptedAccountPayment(entry.Id, payer.Id, true), null)
                : throw new RuleException("CONFLICT", "A different payment was already recorded under this identity.");
        await RefuseUsedAsync(scope, till, ct);
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO credit_entry (id, org_id, customer_id, kind, amount, method, shift_id, actor_id, occurred_at)
            VALUES ({entry.Id}, {scope.OrgId}, {payer.Id}, 'payment', {-entry.Amount}, {entry.Method}, {till?.ShiftId},
              {scope.Context.ActorId}, {entry.At})
            """,
            ct
        );
        await Journal.PostAsync(
            scope,
            new JournalEntry("credit", entry.Id, entry.At, null, "Payment on account"),
            AccountPostings.Payment(entry.Method, entry.Amount),
            ct
        );
        await AccountWakes.OneAsync(scope, payer.Id, ct);
        var audit = new JsonObject
        {
            ["id"] = payer.Id.ToString(),
            ["entryId"] = entry.Id.ToString(),
            ["method"] = entry.Method,
            ["amount"] = entry.Amount,
            ["shiftId"] = till?.ShiftId.ToString(),
            ["reference"] = till?.Reference,
        };
        return new Outcome<AcceptedAccountPayment>(
            new AcceptedAccountPayment(entry.Id, payer.Id, false),
            new AuditDetails(audit) { Entity = "customer", EntityId = payer.Id }
        );
    }

    /// <summary>One MoMo transfer is one payment, however often its id is typed in, and at whichever till.</summary>
    private static async Task RefuseUsedAsync(CommandScope scope, AccountPayment? till, CancellationToken ct)
    {
        if (till is not { Method: TenderKinds.Momo, Reference: { } reference })
            return;
        var used = await scope.Db.FirstAsync(
            $"""
            SELECT EXISTS (SELECT 1 FROM audit_log WHERE org_id = {scope.OrgId} AND command = {Command}
              AND lower(trim(payload->>'reference')) = lower({reference.Trim()}))
            """,
            r => r.GetBoolean(0),
            ct
        );
        if (used)
            throw new RuleException("REFERENCE_USED", $"MoMo transaction {reference.Trim()} was already paid onto an account.");
    }

    /// <summary>
    /// Whose balance falls: a merged customer's payment goes to the one they became, and an archived customer can still pay
    /// what they owe.
    /// </summary>
    private static async Task<Customer> PayerAsync(CommandScope scope, Guid id, CancellationToken ct)
    {
        var named = await CustomerReader.RequireAsync(scope.Db, scope.OrgId, id, true, ct);
        var winner = await CustomerReader.WinnerAsync(scope.Db, named, ct);
        return winner.Id == named.Id ? named : await CustomerReader.RequireAsync(scope.Db, scope.OrgId, winner.Id, true, ct);
    }
}
