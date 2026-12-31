using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Npgsql;
using Shopper.Application.Verification;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

public sealed record OrderReviewForm(int Rating, string? Comment = null, Guid? Key = null, string? Review = null);

public sealed record ReviewRow(string Author, int Rating, string? Comment, DateTimeOffset Published);

internal sealed record Invitation(Guid OrgId, Guid OrderId, long Exp);

public sealed class Reviews(CommandRunner commands, PublicSite site)
{
    public static Task<List<ReviewRow>> LatestAsync(NpgsqlConnection db, Guid org, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT author_name,rating,comment,published_at FROM order_review
            WHERE org_id={org} AND status='published' ORDER BY published_at DESC,id DESC LIMIT 10
            """,
            r => new ReviewRow(r.GetString(0), r.GetInt32(1), r.Text(2), r.Time(3)),
            ct
        );

    public string Link(Guid org, Guid order, string slug, DateTimeOffset deadline)
    {
        var token = SignedLink.Create(
            site.LinkSecret!,
            new Invitation(org, order, deadline.ToUnixTimeMilliseconds()),
            ReviewJson.Default.Invitation
        );
        return new Uri(site.Storefront!, $"/shop/{slug}/orders/{order}?r={token}").ToString();
    }

    public Task<OrderView?> OpenAsync(NpgsqlConnection db, Guid org, Guid order, string proof, CancellationToken ct)
    {
        Require(org, order, proof);
        return OrderView.ReadAsync(db, org, order, null, ct);
    }

    public Task SubmitAsync(CommandContext context, Guid order, OrderReviewForm form, CancellationToken ct)
    {
        var digest = form.Key is { } key ? StorefrontOrders.Digest(key) : null;
        if (digest is null)
            Require(context.OrgId, order, form.Review);
        var comment = string.IsNullOrWhiteSpace(form.Comment) ? null : form.Comment.Trim();
        if (form.Rating is < 1 or > 5 || comment is { Length: > 500 })
            throw new RuleException("REVIEW", "Choose one to five stars and write up to 500 characters.");
        return commands.RunAsync(
            "review.submitted",
            context,
            async scope =>
            {
                var id = await scope.Db.FirstAsync(
                    $"""
                    INSERT INTO order_review(org_id,order_id,branch_id,author_name,rating,comment)
                    SELECT org_id,id,branch_id,split_part(customer_name,' ',1),{form.Rating},{comment}
                    FROM online_order WHERE org_id={scope.OrgId} AND id={order} AND status='completed'
                      AND completed_at BETWEEN now()-interval '9 days' AND now()
                      AND ({digest}::text IS NULL OR view_token_digest={digest})
                    ON CONFLICT(org_id,order_id) DO NOTHING RETURNING id
                    """,
                    r => r.GetGuid(0),
                    ct
                );
                if (id == Guid.Empty)
                    throw new RuleException("CONFLICT", "This order is not open for a review.");
                var run = $"review-{order}";
                var first = await scope.ClaimAsync(run, "order-review", ct);
                scope.Stage(new CaseMoved(scope.OrgId, "order-review", order, run, !first));
                return new Outcome<bool>(
                    true,
                    new AuditDetails(new JsonObject { ["reviewId"] = id.ToString() }) { Entity = "order_review", EntityId = id }
                );
            },
            ct
        );
    }

    private void Require(Guid org, Guid order, string? token)
    {
        if (
            token is null
            || SignedLink.Read(site.LinkSecret, token, ReviewJson.Default.Invitation) is not { } link
            || (link.OrgId, link.OrderId) != (org, order)
            || link.Exp <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        )
            throw new RuleException("NOT_FOUND", "There is no review here.");
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
)]
[JsonSerializable(typeof(Invitation))]
internal sealed partial class ReviewJson : JsonSerializerContext;
