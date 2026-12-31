using Npgsql;
using Shopper.Application.Registers;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;
using Shopper.Server.Live;
using Shopper.Server.Setup;

namespace Shopper.Server.Pages;

/// <summary>Every register of the shop, and the code that adds the next one.</summary>
/// <param name="Address">The local box or the hosted enrolment URL for this shop.</param>
public sealed record TillsPage(
    [property: InertiaPropType(typeof(List<RegisterRow>))] InertiaProp Tills,
    IReadOnlyList<BranchChoice> Branches,
    string Address
) : IInertiaPage
{
    public static string Component => "tills";

    public static async Task<IResult> Handle(
        HttpContext http,
        NpgsqlDataSource source,
        ServerMode mode,
        IConfiguration configuration,
        CancellationToken ct
    )
    {
        var user = WebUser.Of(http);
        var address = $"{http.Request.Scheme}://{http.Request.Host}";
        if (mode.Role == HostRole.Staff)
        {
            var api = PublicServices.Endpoint(configuration["SHOPPER_API_ORIGIN"] ?? "http://127.0.0.1:5183");
            await using var db = await source.OpenConnectionAsync(ct);
            var slug = await db.FirstAsync($"SELECT slug FROM org WHERE id={user.OrgId}", r => r.GetString(0), ct);
            address = new Uri(api, $"/shop/{Uri.EscapeDataString(slug!)}").AbsoluteUri;
        }
        return Render(
            new TillsPage(
                Prop(async stop =>
                    {
                        await using var db = await source.OpenConnectionAsync(stop);
                        return await RegisterList.ReadAsync(db, user.OrgId, user.Branches, stop);
                    })
                    .Live(LiveEvents.Of(user.OrgId, Topics.Registers)),
                await BranchChoice.AllAsync(source, user.OrgId, user.Branches, ct),
                address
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
