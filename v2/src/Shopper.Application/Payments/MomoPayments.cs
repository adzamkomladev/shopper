using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Changes;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Domain.Customers;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Payments;

/// <summary>One mobile money payment's record. What the payer does on their phone reaches it through its workflow.</summary>
public sealed class MomoPayments(CommandRunner commands, IMomoProvider provider)
{
    internal const string Started = "payment.momo.started";

    public bool Ready => provider.Ready;

    /// <summary>Writes the payment and starts asking the payer. The same reference asked for again is the same payment.</summary>
    public Task<MomoView> StartAsync(CommandContext context, MomoRequest request, CancellationToken ct) =>
        commands.RunAsync(Started, context, scope => StartAsync(scope, request, ct), ct);

    /// <summary>For a command that also puts the payment on a basket.</summary>
    internal async Task<Outcome<MomoView>> StartAsync(CommandScope scope, MomoRequest request, CancellationToken ct)
    {
        if (request.Amount is < Money.Pesewa or > Money.Max || request.Amount % Money.Pesewa != 0)
            throw new RuleException("MALFORMED", "MoMo takes whole pesewas, at least one.");
        if (request.Network is not ("mtn" or "telecel" or "airteltigo"))
            throw new RuleException("MALFORMED", "Choose MTN, Telecel or AT.");
        if (request.Reference is { Version: not 7 })
            throw new RuleException("MALFORMED", "The payment's reference is not valid.");
        var phone = CustomerFields.NormalPhone(request.Phone)
            ?? throw new RuleException("MALFORMED", "Enter a Ghana phone number, for example 024 123 4567.");
        return await StartAsync(scope, request, request.Reference ?? Guid.CreateVersion7(), phone, ct);
    }

    private async Task<Outcome<MomoView>> StartAsync(
        CommandScope scope,
        MomoRequest request,
        Guid id,
        string phone,
        CancellationToken ct
    )
    {
        var context = scope.Context;
        var fingerprint = CanonicalJson.Sha256(phone);
        var saved = await scope.Db.FirstAsync(
            $"""
            SELECT org_id = {scope.OrgId} AND device_id = {context.DeviceId} AND cashier_id = {context.ActorId}
              AND amount = {request.Amount} AND network = {request.Network} AND phone_fingerprint = {fingerprint}
            FROM payment WHERE id = {id}
            """,
            r => (bool?)r.GetBoolean(0),
            ct
        );
        if (saved is { } same)
            return same
                ? new Outcome<MomoView>((await FindAsync(scope.Db, scope.OrgId, id.ToString(), ct))!, null)
                : throw new RuleException("CONFLICT", "That payment reference was already used for another payment.");
        var chosen = await scope.Db.FirstAsync(
            $"SELECT momo_provider FROM org WHERE id = {scope.OrgId}",
            r => r.GetString(0),
            ct
        );
        // shortcut: only Paystack is connected; a shop that chose Hubtel in v1 needs that client brought over first.
        if (!provider.Ready || chosen != "paystack")
            throw new RuleException("MOMO_OFF", "Mobile money is not set up for this shop. Pay another way.");
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO payment (id, org_id, branch_id, device_id, cashier_id, reference, amount, phone, phone_fingerprint, network)
            VALUES ({id}, {scope.OrgId}, {context.BranchId}, {context.DeviceId}, {context.ActorId}, {id.ToString()},
              {request.Amount}, {Masked(phone)}, {fingerprint}, {request.Network})
            """,
            ct
        );
        var email = await scope.Db.FirstAsync(
            $"""SELECT email FROM "user" WHERE org_id = {scope.OrgId} AND id = {context.ActorId}""",
            r => r.GetString(0),
            ct
        );
        scope.Stage(new MomoMoved(scope.OrgId, id.ToString(), new MomoMessage(MomoMessage.Charge, phone, email)));
        var view = (await FindAsync(scope.Db, scope.OrgId, id.ToString(), ct))!;
        var audit = new JsonObject { ["reference"] = view.Reference, ["amount"] = view.Amount };
        return new Outcome<MomoView>(view, new AuditDetails(audit) { Entity = "payment", EntityId = id });
    }

    /// <summary>Hands the code the payer read out to the waiting workflow.</summary>
    public Task<MomoView> SubmitCodeAsync(CommandContext context, string reference, string code, CancellationToken ct)
    {
        if (code.Length is < 4 or > 10 || !code.All(char.IsAsciiDigit))
            throw new RuleException("MALFORMED", "Enter the code from the payer's phone, digits only.");
        return commands.RunAsync(
            "payment.momo.code",
            context,
            async scope =>
            {
                var view = await RequireAsync(scope.Db, scope.Context, reference, ct);
                if (view.Status != MomoStatus.Code)
                    throw new RuleException("CONFLICT", "This payment is not waiting for a code.");
                scope.Stage(new MomoMoved(scope.OrgId, reference, new MomoMessage(MomoMessage.SendCode, Code: code)));
                return new Outcome<MomoView>(view, new AuditDetails(new JsonObject { ["reference"] = reference }));
            },
            ct
        );
    }

    /// <summary>A payment as the register that asked for it may see it: its own cashier's, on its own device.</summary>
    public static async Task<MomoView> RequireAsync(
        NpgsqlConnection db,
        CommandContext context,
        string reference,
        CancellationToken ct
    )
    {
        var own = await db.FirstAsync(
            $"""
            SELECT true FROM payment WHERE org_id = {context.OrgId} AND reference = {reference}
              AND device_id = {context.DeviceId} AND cashier_id = {context.ActorId}
            """,
            r => r.GetBoolean(0),
            ct
        );
        return own
            ? (await FindAsync(db, context.OrgId, reference, ct))!
            : throw new RuleException("NOT_FOUND", "Payment not found");
    }

    /// <summary>What this register's cashier asked for and has not used in a sale, so a restarted till can pick it up.</summary>
    public static Task<List<MomoView>> UnusedAsync(NpgsqlConnection db, CommandContext context, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT p.reference, p.amount, p.phone, p.network, p.status, p.failure_reason, p.updated_at FROM payment p
            WHERE p.org_id = {context.OrgId} AND p.device_id = {context.DeviceId} AND p.cashier_id = {context.ActorId}
              AND p.status IN ('pending', 'otp', 'confirmed')
              AND NOT EXISTS (SELECT 1 FROM sale_tender t WHERE t.org_id = p.org_id AND t.payment_id = p.id)
            ORDER BY p.created_at
            """,
            Read,
            ct
        );

    public static Task<MomoView?> FindAsync(NpgsqlConnection db, Guid orgId, string reference, CancellationToken ct) =>
        db.FirstAsync(
            $"""
            SELECT reference, amount, phone, network, status, failure_reason, updated_at FROM payment
            WHERE org_id = {orgId} AND reference = {reference}
            """,
            Read,
            ct
        );

    internal static MomoView Read(NpgsqlDataReader r) =>
        new(r.GetString(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.Text(5), r.Time(6));

    private static string Masked(string phone) => $"******{phone[^4..]}";
}
