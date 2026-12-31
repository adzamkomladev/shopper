using System.Text.Json;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Customers;
using Shopper.Application.Registers;
using Shopper.Apps.Aster.Setup;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;

namespace Shopper.Apps.Aster.Registers;

/// <summary>Customers from a till: added and edited offline, and their accounts asked about while it is online.</summary>
internal static class CustomerApi
{
    public static void MapCustomers(this RouteGroupBuilder api)
    {
        api.MapPost("/sync/customers", ChangeAsync);
        api.MapPost("/sync/customers/holds", HoldAsync);
        api.MapPost("/sync/customers/holds/{id:guid}/release", ReleaseAsync);
        api.MapPost("/sync/customers/{id:guid}/account", AccountAsync);
        api.MapPost("/sync/accounts/payments", PayAsync);
    }

    /// <summary>A refusal here is final for the till, so it answers 200 with the reason. Anything else is tried again.</summary>
    private static async Task<IResult> ChangeAsync(
        CustomerUpload upload,
        HttpContext http,
        TillCustomers customers,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct, upload);
        var (accepted, rejected) = await Uploads.DecideAsync(() =>
            customers.AcceptAsync(register, upload.Customer, upload.Proof, upload.RequestId, Build.Version, ct)
        );
        return Results.Json(new CustomerReply(upload.RequestId, accepted, rejected), ContractsJson.Default.CustomerReply);
    }

    private static async Task<IResult> PayAsync(
        AccountPaymentUpload upload,
        HttpContext http,
        AccountPayments payments,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct, upload);
        var (accepted, rejected) = await Uploads.DecideAsync(() =>
            payments.AcceptAsync(register, upload.Payment, upload.Proof, Build.Version, ct)
        );
        return Results.Json(
            new AccountPaymentReply(upload.RequestId, accepted, rejected),
            ContractsJson.Default.AccountPaymentReply
        );
    }

    private static async Task<IResult> HoldAsync(
        HoldRequest request,
        HttpContext http,
        AccountHolds holds,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct, request);
        var reply = await holds.CreateAsync(register, request, Build.Version, ct);
        var status = reply.Replayed ? StatusCodes.Status200OK : StatusCodes.Status201Created;
        return Results.Json(reply, ContractsJson.Default.HoldReply, statusCode: status);
    }

    private static async Task<IResult> ReleaseAsync(
        Guid id,
        ReleaseRequest request,
        HttpContext http,
        AccountHolds holds,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct, request);
        return Results.Json(await holds.ReleaseAsync(register, id, request, Build.Version, ct), ContractsJson.Default.HoldReply);
    }

    private static async Task<IResult> AccountAsync(
        Guid id,
        AccountRequest request,
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct, request);
        await using var db = await source.OpenConnectionAsync(ct);
        var claimed = (request.Session.OrgId, request.Session.SessionId);
        await CashierSessions.RequireAsync(db, register, claimed, request.Proof, Permissions.Sell, null, ct);
        var (_, account) = await CustomerReader.AccountAsync(db, register.OrgId, id, ct);
        return Results.Json(account, ContractsJson.Default.AccountView);
    }
}

internal static class Uploads
{
    /// <summary>Turns a rule's refusal into the reason a till stops sending. A fault on this side still fails the request.</summary>
    public static async Task<(T? Accepted, Rejection? Rejected)> DecideAsync<T>(Func<Task<T>> accept)
        where T : class
    {
        try
        {
            return (await accept(), null);
        }
        catch (RuleException refused) when (refused.Code != "MOVING")
        {
            return (null, new Rejection(refused.Code, refused.Message));
        }
        catch (PostgresException taken) when (taken.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return (null, new Rejection("CONFLICT", "This was already recorded under another identity."));
        }
    }
}
