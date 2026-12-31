using Microsoft.AspNetCore.Http.Metadata;
using Shopper.Contracts;
using Shopper.Domain;

namespace Shopper.Apps.Aster.Registers;

/// <summary>Turns a refusal into a status a till can act on. Anything else stays a 500 and is logged.</summary>
internal static class ApiErrors
{
    public static async ValueTask<object?> HandleAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (RuleException refused)
        {
            var status = refused.Code switch
            {
                "INVALID_DEVICE" or "INVALID_SESSION" or "SIGN_IN" => StatusCodes.Status401Unauthorized,
                "LICENCE_LOCKED" => StatusCodes.Status402PaymentRequired,
                "FORBIDDEN" or "SCOPE" or "PERMISSION_DENIED" => StatusCodes.Status403Forbidden,
                "NO_SHOP" or "PRODUCT_UNKNOWN" or "NOT_FOUND" => StatusCodes.Status404NotFound,
                "PROTOCOL" or "CONFLICT" => StatusCodes.Status409Conflict,
                "NOT_ELIGIBLE" or "MOMO_OFF" or "CREDIT_LIMIT" or "LOYALTY_OFF" or "ARCHIVED" or "POINTS_SHORT" =>
                    StatusCodes.Status409Conflict,
                "MOVING" => StatusCodes.Status423Locked,
                "MALFORMED" => StatusCodes.Status400BadRequest,
                "FILE_TOO_LARGE" => StatusCodes.Status413PayloadTooLarge,
                "STORAGE_OFF" => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status422UnprocessableEntity,
            };
            return Results.Json(
                new ErrorResponse(refused.Message, refused.Code, Available: refused.Available),
                ContractsJson.Default.ErrorResponse,
                statusCode: status
            );
        }
    }
}

internal sealed record RequestSize(long? MaxRequestBodySize) : IRequestSizeLimitMetadata;
