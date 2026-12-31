using System.Text.Json;
using Npgsql;
using Shopper.Application.Billing;
using Shopper.Application.Orders;
using Shopper.Application.Payments;
using Shopper.Application.Registers;
using Shopper.Apps.Aster.Setup;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Registers;

/// <summary>Mobile money: a till asks for it and follows it, and the provider reports on it.</summary>
internal static class PaymentApi
{
    private const long LargestBody = 16 * 1024;
    private const long LargestEvent = 256 * 1024;

    public static void MapPayments(this RouteGroupBuilder api)
    {
        var momo = api.MapGroup("/payments/momo").WithMetadata(new RequestSize(LargestBody));
        momo.MapPost("", StartAsync);
        momo.MapGet("", UnusedAsync);
        momo.MapGet("/{reference}", OneAsync);
        momo.MapPost("/{reference}/otp", CodeAsync);
        api.MapPost("/webhooks/hubtel", HubtelAsync).WithMetadata(new RequestSize(LargestBody));
        // Public: the signature is what proves the sender.
        api.MapPost("/webhooks/paystack", WebhookAsync).WithMetadata(new RequestSize(LargestEvent));
    }

    private static async Task<IResult> StartAsync(
        MomoRequest request,
        HttpContext http,
        MomoPayments payments,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var context = await CashierAsync(http, source, ct);
        var view = await payments.StartAsync(context, request, ct);
        return Results.Json(view, ContractsJson.Default.MomoView, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> UnusedAsync(HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        var context = await CashierAsync(http, source, ct);
        await using var db = await source.OpenConnectionAsync(ct);
        return Results.Json(new MomoList(await MomoPayments.UnusedAsync(db, context, ct)), ContractsJson.Default.MomoList);
    }

    private static async Task<IResult> OneAsync(string reference, HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        var context = await CashierAsync(http, source, ct);
        await using var db = await source.OpenConnectionAsync(ct);
        return Results.Json(await MomoPayments.RequireAsync(db, context, reference, ct), ContractsJson.Default.MomoView);
    }

    private static async Task<IResult> CodeAsync(
        string reference,
        MomoCode code,
        HttpContext http,
        MomoPayments payments,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var context = await CashierAsync(http, source, ct);
        var view = await payments.SubmitCodeAsync(context, reference, code.Otp, ct);
        return Results.Json(view, ContractsJson.Default.MomoView);
    }

    // Hubtel sends no signature. Use the callback only to find a reference to check against the provider.
    private static async Task<IResult> HubtelAsync(
        HttpContext http,
        NpgsqlDataSource source,
        MomoGateways gateways,
        MomoUpdates updates,
        OrderPayments orders,
        CancellationToken ct
    )
    {
        if (gateways.For("hubtel") is not { } hubtel)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var received = Results.Text("""{"received":true}""", "application/json");
        if (await Hubtel.ReadCallbackAsync(http.Request.Body, ct) is not { } reference)
            return received;
        await using var db = await source.OpenConnectionAsync(ct);
        var payment = await db.FirstAsync(
            $"""
            SELECT amount,false FROM payment WHERE reference={reference} AND provider='hubtel' AND status<>'confirmed'
            UNION ALL
            SELECT amount,true FROM order_payment WHERE id={Guid.Parse(reference)} AND provider='hubtel' AND status<>'confirmed'
            """,
            r => (Amount: r.GetInt64(0), Order: r.GetBoolean(1)),
            ct
        );
        await db.CloseAsync();
        if (payment.Amount == 0)
            return received;
        var answer = await hubtel.VerifyAsync(reference, payment.Amount, ct);
        if (answer.Status is not (MomoStatus.Confirmed or MomoStatus.Failed))
            return received;
        var kind = answer.Status == MomoStatus.Confirmed ? "charge.success" : "charge.failed";
        var sent = new ProviderEvent(
            kind,
            reference,
            payment.Amount,
            answer.Message,
            Currency: "GHS",
            Provider: "hubtel",
            TransactionId: answer.ProviderReference
        );
        if (payment.Order)
            await orders.ApplyAsync(sent, Build.Version, ct);
        else
            await updates.ApplyAsync(sent, Build.Version, ct);
        return received;
    }

    private static async Task<IResult> WebhookAsync(
        HttpContext http,
        PaystackSettings settings,
        MomoUpdates updates,
        MomoRefunds refunds,
        LicenceSales licences,
        OrderPayments orders,
        OrderRefunds orderRefunds,
        CancellationToken ct
    )
    {
        // Signed as sent, so it is checked before anything reads it as JSON.
        using var body = new MemoryStream();
        await http.Request.Body.CopyToAsync(body, ct);
        var headers = http.Request.Headers;
        ProviderEvent? sent;
        try
        {
            sent = PaystackWebhook.Read(
                settings,
                body.ToArray(),
                headers[PaystackWebhook.Header],
                headers[PaystackWebhook.OlderHeader],
                DateTimeOffset.UtcNow
            );
        }
        catch (JsonException)
        {
            throw new RuleException("MALFORMED", "This event cannot be read.");
        }
        if (sent is null)
            throw new RuleException("SIGN_IN", "Invalid Paystack signature");
        // An event about nothing here is still received: refusing it would have Paystack send it for days.
        if (
            !await orderRefunds.ApplyAsync(sent, Build.Version, ct)
            && !await orders.ApplyAsync(sent, Build.Version, ct)
            && !await licences.ApplyAsync(sent, Build.Version, ct)
            && !await updates.ApplyAsync(sent, Build.Version, ct)
        )
            await refunds.ApplyAsync(sent, Build.Version, ct);
        return Results.Text("""{"received":true}""", "application/json");
    }

    private static async Task<CommandContext> CashierAsync(HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        return await RegisterSessions.RequireAsync(
            source,
            register,
            RegisterAuth.ProofOf(http),
            Permissions.TakeMomo,
            Build.Version,
            ct
        );
    }
}
