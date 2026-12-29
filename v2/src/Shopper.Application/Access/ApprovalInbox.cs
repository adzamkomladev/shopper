using System.Text.Json;
using Npgsql;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Access;

public sealed record WaitingApproval(
    Guid Id,
    string Kind,
    string Branch,
    string Register,
    string Cashier,
    long Amount,
    string? Receipt,
    string? Reason,
    ReturnGoods? Goods,
    DateTimeOffset ExpiresAt
);

public static class ApprovalInbox
{
    /// <summary>Managers see only their kinds and branches. A register may look up only its own request.</summary>
    public static async Task<List<ApprovalView>> ReadAsync(
        NpgsqlConnection db,
        CommandContext context,
        Guid? id,
        CancellationToken ct
    )
    {
        if (context.ActorId is not { } user)
            throw new RuleException("INVALID_SESSION", "Sign in again.");
        var register = context.DeviceId is not null;
        if (register && (id is null || context.BranchId is null))
            throw new RuleException("FORBIDDEN", "Only managers can see this list.");
        var now = DateTimeOffset.UtcNow;
        var branch = register ? context.BranchId : null;
        var discount = await Grants.HoldsAsync(
            db,
            context.OrgId,
            user,
            register ? Permissions.Sell : Permissions.Discount,
            branch,
            now,
            ct
        );
        var refund = await Grants.HoldsAsync(
            db,
            context.OrgId,
            user,
            register ? Permissions.RequestRefund : Permissions.ApproveRefund,
            branch,
            now,
            ct
        );
        if (!discount && !refund)
            throw new RuleException("FORBIDDEN", "Your role does not allow approvals.");
        var branches = register
            ? new[] { context.BranchId!.Value }
            : (await Grants.BranchesAsync(db, context.OrgId, user, ct)).ToArray();
        var rows = await db.QueryAsync(
            $"""
            SELECT * FROM approval_request WHERE org_id = {context.OrgId}
              AND (({id}::uuid IS NULL AND status = 'pending' AND expires_at > now()) OR id = {id}::uuid)
              AND (({discount} AND kind = 'discount') OR ({refund} AND kind = 'refund'))
              AND ({branches.Length == 0} OR branch_id = ANY({branches}))
              AND (NOT {register} OR (device_id = {context.DeviceId}::uuid AND requested_by = {user}))
            ORDER BY created_at DESC LIMIT 100
            """,
            Read,
            ct
        );
        if (id is not null && rows.Count == 0)
            throw new RuleException("NOT_FOUND", "Approval not found.");
        return rows;
    }

    public static async Task<List<WaitingApproval>> WaitingAsync(
        NpgsqlConnection db,
        CommandContext context,
        CancellationToken ct
    )
    {
        var inbox = await ReadAsync(db, context, null, ct);
        var ids = inbox.Where(row => row.RequestedBy != context.ActorId).Select(row => row.Id).ToArray();
        return await db.QueryAsync(
            $"""
            SELECT a.*,b.name AS branch,d.name AS register,u.name AS cashier
            FROM approval_request a
            JOIN branch b ON b.org_id=a.org_id AND b.id=a.branch_id
            JOIN device d ON d.org_id=a.org_id AND d.id=a.device_id
            JOIN "user" u ON u.org_id=a.org_id AND u.id=a.requested_by
            WHERE a.org_id={context.OrgId} AND a.id=ANY({ids}) AND a.status='pending' AND a.expires_at>now()
            ORDER BY a.expires_at
            """,
            r =>
            {
                var ask = Read(r);
                return new WaitingApproval(
                    ask.Id,
                    ask.Kind,
                    (string)r["branch"],
                    (string)r["register"],
                    (string)r["cashier"],
                    ask.Subject.Amount,
                    ask.Subject.ReceiptNumber,
                    ask.Subject.Reason,
                    ask.Subject.Goods,
                    ask.ExpiresAt
                );
            },
            ct
        );
    }

    internal static ApprovalView Read(NpgsqlDataReader r)
    {
        var subject = System.Text.Json.Nodes.JsonNode.Parse(r.GetString(r.GetOrdinal("subject")))!;
        return new ApprovalView(
            r.GetGuid(r.GetOrdinal("id")),
            r.GetString(r.GetOrdinal("kind")),
            r.GetGuid(r.GetOrdinal("branch_id")),
            r.GetGuid(r.GetOrdinal("device_id")),
            r.GetGuid(r.GetOrdinal("requested_by")),
            new ApprovalSubject(
                subject["amount"]!.GetValue<long>(),
                subject["reason"]?.GetValue<string>(),
                subject["saleId"]?.GetValue<Guid>(),
                subject["receiptNumber"]?.GetValue<string>(),
                subject["goods"]?.Deserialize(ContractsJson.Default.ReturnGoods)
            ),
            r.GetString(r.GetOrdinal("status")),
            r.Maybe<Guid>(r.GetOrdinal("decided_by")),
            r.Maybe<DateTimeOffset>(r.GetOrdinal("decided_at")),
            r.Text(r.GetOrdinal("decline_reason")),
            r.Time(r.GetOrdinal("expires_at"))
        );
    }
}
