using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Access;

public sealed class ApprovalRequests(CommandRunner commands)
{
    public Task<ApprovalView> RequestAsync(CommandContext context, ApprovalAsk ask, CancellationToken ct) =>
        commands.RunAsync(
            "approval.requested",
            context,
            async scope =>
            {
                if (context is not { ActorId: { } actor, DeviceId: { } device, BranchId: { } branch })
                    throw new RuleException("FORBIDDEN", "Only a signed-in register can ask.");
                var reason = ask.Reason.Trim();
                if (
                    ask.Kind is not ("refund" or "discount")
                    || ask.Amount <= 0
                    || reason.Length is 0 or > 500
                    || ask.ReceiptNumber?.Length > 40
                    || (ask.Kind == "refund") != ask.SaleId.HasValue
                    || ask.SaleId is { Version: not 7 }
                    || ask.Id is { Version: not 7 }
                    || (
                        ask.Goods is { } goods
                        && (
                            ask.Kind != "refund"
                            || goods.Method is not ("cash" or "momo" or "card")
                            || goods.Lines.Count == 0
                            || goods.Lines.Any(line => line is not { Name.Length: > 0, Unit.Length: > 0, Quantity: > 0 })
                        )
                    )
                )
                    throw new RuleException(
                        "MALFORMED",
                        "Give the exact discount or refund amount, the reason and the sale for a refund."
                    );
                var permission = ask.Kind == "refund" ? Permissions.RequestRefund : Permissions.Sell;
                if (!await Grants.HoldsAsync(scope.Db, scope.OrgId, actor, permission, branch, DateTimeOffset.UtcNow, ct))
                    throw new RuleException("FORBIDDEN", "You cannot ask for this approval.");
                var id = ask.Id ?? Guid.CreateVersion7();
                var subject = new ApprovalSubject(ask.Amount, reason, ask.SaleId, ask.ReceiptNumber, ask.Goods);
                var json = JsonSerializer.SerializeToNode(subject, ContractsJson.Default.ApprovalSubject);
                var row = await scope.Db.FirstAsync(
                    $"""
                    INSERT INTO approval_request (id,org_id,branch_id,device_id,requested_by,kind,subject,expires_at)
                    VALUES ({id},{scope.OrgId},{branch},{device},{actor},{ask.Kind},{json},clock_timestamp() + interval '10 minutes')
                    ON CONFLICT (id) DO NOTHING RETURNING *
                    """,
                    ApprovalInbox.Read,
                    ct
                );
                if (row is null)
                {
                    var old = await scope.Db.FirstAsync(
                        $"SELECT * FROM approval_request WHERE org_id = {scope.OrgId} AND id = {id}",
                        ApprovalInbox.Read,
                        ct
                    );
                    if (
                        old is null
                        || (old.DeviceId, old.BranchId, old.RequestedBy, old.Kind, old.Subject)
                            != (device, branch, actor, ask.Kind, subject)
                    )
                        throw new RuleException("CONFLICT", "This number already belongs to a different request.");
                    return new Outcome<ApprovalView>(old, null);
                }
                scope.Stage(new ApprovalMoved(scope.OrgId, id, row.ExpiresAt, false));
                return new Outcome<ApprovalView>(row, About(row));
            },
            ct
        );

    public Task<ApprovalView> DecideAsync(CommandContext context, Guid id, ApprovalAnswer answer, CancellationToken ct) =>
        commands.RunAsync(
            "approval.decided",
            context,
            async scope =>
            {
                var reason = answer.Reason?.Trim();
                if (
                    answer.Decision is not ("approved" or "declined")
                    || reason?.Length is 0 or > 500
                    || (answer.Decision == "approved" && reason is not null)
                )
                    throw new RuleException("MALFORMED", "Approve or decline. Give a reason only when declining.");
                if (context.DeviceId is not null)
                    throw new RuleException("FORBIDDEN", "Answer from the back office.");
                var request = (await ApprovalInbox.ReadAsync(scope.Db, context, id, ct)).Single();
                if (request.RequestedBy == context.ActorId)
                    throw new RuleException("CONFLICT", "You cannot answer your own request.");
                if ((request.Status, request.DecidedBy, request.DeclineReason) == (answer.Decision, context.ActorId, reason))
                    return new Outcome<ApprovalView>(request, null);
                var saved = await scope.Db.FirstAsync(
                    $"""
                    UPDATE approval_request SET status = {answer.Decision}, decided_by = {context.ActorId},
                        decided_at = clock_timestamp(), decline_reason = {reason}, updated_at = clock_timestamp()
                    WHERE org_id = {scope.OrgId} AND id = {id} AND status = 'pending' AND expires_at > clock_timestamp()
                    RETURNING *
                    """,
                    ApprovalInbox.Read,
                    ct
                ) ?? throw new RuleException("CONFLICT", "This request was already answered or expired.");
                if (saved.Status == "approved")
                    scope.Context = context with { ApproverId = context.ActorId };
                scope.Stage(new ApprovalMoved(scope.OrgId, id, request.ExpiresAt, true));
                return new Outcome<ApprovalView>(saved, About(saved));
            },
            ct
        );

    public async Task<string> CloseAsync(CommandContext context, Guid id, CancellationToken ct)
    {
        var saved = await commands.RunStepAsync(
            "approval.closed",
            context,
            new Checkpoint(Key(id), "approval", "closed", "completed"),
            async scope =>
            {
                var row = await scope.Db.FirstAsync(
                    $"""
                    UPDATE approval_request SET status = 'expired', updated_at = clock_timestamp()
                    WHERE org_id = {scope.OrgId} AND id = {id} AND status = 'pending' AND expires_at <= clock_timestamp()
                    RETURNING *
                    """,
                    ApprovalInbox.Read,
                    ct
                );
                if (row is not null)
                    await scope.AuditAsync("approval.expired", About(row), ct);
                row ??= await scope.Db.FirstAsync(
                    $"SELECT * FROM approval_request WHERE org_id = {scope.OrgId} AND id = {id} AND status <> 'pending'",
                    ApprovalInbox.Read,
                    ct
                ) ?? throw new RuleException("CONFLICT", "An approval is still pending.");
                return new Outcome<JsonObject>(
                    new JsonObject { ["status"] = row.Status },
                    row.Status == "expired" ? null : About(row)
                );
            },
            ct
        );
        return saved["status"]!.GetValue<string>();
    }

    public static string Key(Guid id) => id.ToString();

    private static AuditDetails About(ApprovalView row) =>
        new(
            new JsonObject
            {
                ["id"] = row.Id.ToString(),
                ["kind"] = row.Kind,
                ["amount"] = row.Subject.Amount,
                ["status"] = row.Status,
            }
        )
        {
            Entity = "approval",
            EntityId = row.Id,
        };
}
