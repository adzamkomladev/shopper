using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Shopper.Application.Access;
using Shopper.Apps.Aster.Live;
using Shopper.Apps.Aster.Setup;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Pages;

/// <summary>The signed-in person and what they may do, read again on every request.</summary>
internal sealed record WebUser(Identity Who, HashSet<string> Permissions, Guid[] Branches)
{
    public Guid OrgId => Who.OrgId;

    /// <summary>A command this person gives from the back office.</summary>
    public CommandContext Context() => new(OrgId, Build.Version) { ActorId = Who.UserId, Role = Who.RoleName };

    public static WebUser Of(HttpContext http) =>
        Find(http) ?? throw new InvalidOperationException("This page needs a signed-in user.");

    public static WebUser? Find(HttpContext http) => http.Items[typeof(WebUser)] as WebUser;

    public static ClaimsPrincipal Principal(Identity who, string scheme) =>
        new(
            new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, who.UserId.ToString()),
                    new Claim(LiveEvents.OrgClaim, who.OrgId.ToString()),
                ],
                scheme
            )
        );

    /// <summary>A deactivated person's cookie stops working on their next click.</summary>
    public static async Task LoadAsync(HttpContext http, RequestDelegate next)
    {
        // A public page never learns who is signed in, so it has nothing about staff to show.
        if (
            Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            && Guid.TryParse(http.User.FindFirstValue(LiveEvents.OrgClaim), out var orgId)
        )
        {
            var current = await http
                .RequestServices.GetRequiredService<WebSignIn>()
                .CurrentAsync(orgId, userId, http.RequestAborted);
            if (current is not { } found)
            {
                await http.SignOutAsync();
                await http.ChallengeAsync();
                return;
            }
            http.Items[typeof(WebUser)] = new WebUser(found.Who, found.Permissions, found.Branches);
        }
        await next(http);
    }

    public void Require(string permission)
    {
        if (!Permissions.Contains(permission))
            throw new RuleException("FORBIDDEN", "Your role does not allow this. Ask a manager.");
    }
}

internal static class PageFilters
{
    /// <summary>Lets in only people who hold the permission. The error page explains the refusal.</summary>
    public static RouteHandlerBuilder Needs(this RouteHandlerBuilder route, string permission) =>
        route
            .RequireAuthorization()
            .AddEndpointFilter(
                async (context, next) =>
                    WebUser.Of(context.HttpContext).Permissions.Contains(permission)
                        ? await next(context)
                        : Results.StatusCode(StatusCodes.Status403Forbidden)
            );

    /// <summary>Sends a refused form back to its page with the reason beside it.</summary>
    public static async ValueTask<object?> ShowRefusal(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        // A page that cannot open says so. Sending its reader elsewhere would explain nothing.
        catch (RuleException) when (HttpMethods.IsGet(context.HttpContext.Request.Method))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
        catch (RuleException refused)
        {
            return Back("/").WithErrors(new Dictionary<string, string> { ["form"] = refused.Message, ["code"] = refused.Code });
        }
    }
}
