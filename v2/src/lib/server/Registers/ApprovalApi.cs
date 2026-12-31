using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain.Access;
using Shopper.Persistence.Commands;
using Shopper.Server.Pages;
using Shopper.Server.Setup;

namespace Shopper.Server.Registers;

internal static class ApprovalApi
{
    internal static void MapApprovals(this RouteGroupBuilder api)
    {
        api.MapPost("/approvals", AskAsync);
        api.MapGet("/approvals/{id:guid}", StatusAsync);
    }

    public static void MapManagerApprovals(this WebApplication app)
    {
        var manager = app.MapGroup("/approvals").RequireAuthorization().AddEndpointFilter(ApiErrors.HandleAsync);
        manager.MapGet("", ListAsync);
        manager.MapGet("/{id:guid}", OneAsync);
        manager.MapPost("/{id:guid}/decision", AnswerAsync);
    }

    private static async Task<IResult> AskAsync(
        ApprovalAsk ask,
        HttpContext http,
        ApprovalRequests approvals,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        var permission = ask.Kind == "refund" ? Permissions.RequestRefund : Permissions.Sell;
        var context = await RegisterSessions.RequireAsync(
            source,
            register,
            RegisterAuth.ProofOf(http),
            permission,
            Build.Version,
            ct
        );
        return Results.Json(await approvals.RequestAsync(context, ask, ct), ContractsJson.Default.ApprovalView, statusCode: 201);
    }

    private static async Task<IResult> StatusAsync(Guid id, HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        // The inbox checks the live permission for the request's kind as well as the register and the cashier.
        var context = await RegisterSessions.RequireAsync(source, register, RegisterAuth.ProofOf(http), null, Build.Version, ct);
        return await FindAsync(id, context, source, ct);
    }

    private static Task<IResult> OneAsync(Guid id, HttpContext http, NpgsqlDataSource source, CancellationToken ct) =>
        FindAsync(id, WebUser.Of(http).Context(), source, ct);

    private static async Task<IResult> FindAsync(Guid id, CommandContext context, NpgsqlDataSource source, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var row = (await ApprovalInbox.ReadAsync(db, context, id, ct)).Single();
        return Results.Json(row, ContractsJson.Default.ApprovalView);
    }

    private static async Task<IResult> ListAsync(HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var rows = await ApprovalInbox.ReadAsync(db, WebUser.Of(http).Context(), null, ct);
        return Results.Json(new ApprovalList(rows), ContractsJson.Default.ApprovalList);
    }

    private static async Task<IResult> AnswerAsync(
        Guid id,
        ApprovalAnswer answer,
        HttpContext http,
        ApprovalRequests approvals,
        CancellationToken ct
    ) =>
        Results.Json(await approvals.DecideAsync(WebUser.Of(http).Context(), id, answer, ct), ContractsJson.Default.ApprovalView);
}
