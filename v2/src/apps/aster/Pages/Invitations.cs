using Shopper.Application.Verification;
using Shopper.Apps.Aster.Setup;

namespace Shopper.Apps.Aster.Pages;

public sealed record InvitationPage(Guid Id, string Token, string Shop, string Email, string Role) : IInertiaPage
{
    public static string Component => "signup/invitation";
}

public sealed record JoinForm(string? Token, string? Name, string? Password);

internal static class InvitationRoutes
{
    public static void MapInvitations(this IEndpointRouteBuilder pages)
    {
        pages.MapGet("/accept-invitation", ShowAsync).WithName("invitation");
        pages
            .MapPost("/accept-invitation/{id:guid}", AcceptAsync)
            .RequireRateLimiting(Services.SignInLimit)
            .WithName("invitation.accept");
    }

    private static async Task<IResult> ShowAsync(Guid id, string? token, Invitations invitations, CancellationToken ct) =>
        await invitations.PreviewAsync(id, token, ct) is { } row
            ? Render(new InvitationPage(id, token!, row.Shop, row.Email, row.Role))
            : Results.NotFound();

    private static async Task<IResult> AcceptAsync(Guid id, JoinForm form, Invitations invitations, CancellationToken ct) =>
        await invitations.AcceptAsync(id, form.Token, form.Name, form.Password, Build.Version, ct)
            ? Results.Redirect("/sign-in")
            : Results.NotFound();
}
