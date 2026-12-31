using Npgsql;
using Shopper.Application.Billing;
using Shopper.Domain;

namespace Shopper.Apps.Aster.Registers;

internal static class LicenceCheck
{
    internal static async Task<IResult> HandleAsync(
        HttpContext http,
        LicenceIssuer issuer,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        if (!issuer.Available)
            return Results.NotFound();
        http.Response.Headers.CacheControl = "private, no-store";
        var request = http.Request;
        var headers = request.Headers;
        var path = headers["shopper-path"].ToString();
        if (request.QueryString.HasValue || path is not ("/licence/confirmations" or "/api/licence/confirmations"))
            return Results.Unauthorized();
        // Both protocols sign the literal empty JSON object. No other request payload is accepted.
        var body = new byte[3];
        if (await request.Body.ReadAtLeastAsync(body, 3, false, ct) != 2 || body[0] != '{' || body[1] != '}')
            return Results.Unauthorized();
        var proof = issuer.Authenticate(
            headers["shopper-licence"].ToString(),
            path,
            headers["shopper-signed-at"].ToString(),
            headers["shopper-signature"].ToString()
        );
        if (proof is null)
            return Results.Unauthorized();
        var reply = await issuer.ConfirmAsync(source, proof, ct);
        return reply is null ? Results.StatusCode(StatusCodes.Status410Gone) : Results.Json(reply, DomainJson.Default.JsonNode);
    }
}
