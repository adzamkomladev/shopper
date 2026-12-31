using Npgsql;
using Shopper.Application.Registers;
using Shopper.Apps.Aster.Live;
using Shopper.Apps.Aster.Setup;
using Shopper.Domain.Access;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Pages;

/// <summary>Every register of the shop, and the code that adds the next one.</summary>
/// <param name="Address">What to type on the new till: the address this page was opened at.</param>
public sealed record TillsPage(
    [property: InertiaPropType(typeof(List<RegisterRow>))] InertiaProp Tills,
    IReadOnlyList<BranchChoice> Branches,
    string Address
) : IInertiaPage
{
    public static string Component => "tills";

    public static async Task<IResult> Handle(HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        var user = WebUser.Of(http);
        return Render(
            new TillsPage(
                Prop(async stop =>
                    {
                        await using var db = await source.OpenConnectionAsync(stop);
                        return await RegisterList.ReadAsync(db, user.OrgId, user.Branches, stop);
                    })
                    .Live(LiveEvents.Of(user.OrgId, Topics.Registers)),
                await BranchChoice.AllAsync(source, user.OrgId, user.Branches, ct),
                $"{http.Request.Scheme}://{http.Request.Host}"
            )
        );
    }
}

public sealed record TillCodeForm(Guid BranchId);

/// <summary>Shown once: only its hash is kept.</summary>
public sealed record TillCode(string Code, DateTimeOffset ExpiresAt);

internal static class TillRoutes
{
    public static void MapTills(this IEndpointRouteBuilder pages)
    {
        pages.MapGet("/tills", TillsPage.Handle).Needs(Permissions.EnrollDevice).WithName("tills");
        pages.MapPost("/tills/code", IssueAsync).Needs(Permissions.EnrollDevice).WithName("tills.code");
    }

    private static async Task<IResult> IssueAsync(
        TillCodeForm form,
        HttpContext http,
        Enrollment enrollment,
        CancellationToken ct
    )
    {
        var issued = await enrollment.IssueAsync(WebUser.Of(http).Context(), form.BranchId, ct);
        return Back("/tills").WithFlash("tillCode", new TillCode(issued.Code, issued.ExpiresAt));
    }
}
