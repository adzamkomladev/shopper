using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Shopper.Application.Workflows;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

public sealed partial class OrderReviewFlow(CommandRunner commands) : CaseFlow(commands, "order-review")
{
    protected override Task<string?> KeyAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"""
            SELECT id FROM online_order WHERE org_id={scope.OrgId} AND id={id} AND status='completed' AND completed_at IS NOT NULL
            """,
            r => $"review-{r.GetGuid(0)}",
            ct
        );

    protected override async Task<CaseWait> AdvanceAsync(CommandScope scope, Guid id, string key, CancellationToken ct)
    {
        var order = await scope.Db.FirstAsync(
            $"""
            SELECT o.completed_at,r.status,r.comment,r.updated_at FROM online_order o
            LEFT JOIN order_review r ON r.org_id=o.org_id AND r.order_id=o.id
            WHERE o.org_id={scope.OrgId} AND o.id={id} AND o.status='completed'
            """,
            r => new
            {
                At = r.Time(0),
                Status = r.Text(1),
                Comment = r.Text(2) ?? "",
                Reviewed = r.Maybe<DateTimeOffset>(3),
            },
            ct
        );
        if (order is null)
            return await EndAsync(scope, id, key, "cancelled", "review.ended", ct);
        var now = DateTimeOffset.UtcNow;
        if (now < order.At.AddHours(48))
            return new CaseWait(order.At.AddHours(48));
        if (order.Status is null)
        {
            if (now >= order.At.AddDays(9))
                return await EndAsync(scope, id, key, "unanswered", "review.ended", ct);
            var reminder = await CommandRunner.StepAsync(
                scope,
                new Checkpoint(key, Kind, "invite", "waiting"),
                _ =>
                {
                    scope.Stage(new OrderTextDue(scope.OrgId, id, true));
                    return Task.FromResult(
                        new Outcome<JsonObject>(new JsonObject { ["queued"] = true }, About(id, key, "queued"))
                    );
                },
                ct
            );
            if (reminder.Audit is { } audit)
                await scope.AuditAsync("review.invite", audit, ct);
            return new CaseWait(order.At.AddDays(9));
        }
        if (order.Status == "flagged" && order.Reviewed?.AddDays(30) > now)
            return new CaseWait(order.Reviewed.Value.AddDays(30));
        if (order.Status != "submitted")
            return await EndAsync(scope, id, key, order.Status, "review.ended", ct);
        var reason =
            Link().IsMatch(order.Comment) ? "Contains a link"
            : Phone().IsMatch(order.Comment) ? "Contains a phone number"
            : Blocked().IsMatch(order.Comment) ? "Uses a blocked word"
            : null;
        var state = reason is null ? "published" : "flagged";
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE order_review SET status={state},flag_reason={reason},published_at=CASE WHEN {reason
                is null} THEN now() END,updated_at=now()
            WHERE org_id={scope.OrgId} AND order_id={id} AND status='submitted'
            """,
            ct
        );
        await scope.AuditAsync("review.screened", About(id, key, state), ct);
        return reason is null ? await EndAsync(scope, id, key, state, "review.published", ct) : new CaseWait(now.AddDays(30));
    }

    [GeneratedRegex(@"https?://|www\.|\b[\w-]+\.(?:com|net|org|gh|io|co)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    [GeneratedRegex(@"(?:\+?233|\b0)[\s-]?\d{2}[\s-]?\d{3}[\s-]?\d{4}|\d{9,}")]
    private static partial Regex Phone();

    [GeneratedRegex(@"\b(?:scam|scammers?|fraud|thieves|thief|idiots?|stupid)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Blocked();
}
