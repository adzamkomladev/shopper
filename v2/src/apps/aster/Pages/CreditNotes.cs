using System.Security.Cryptography;
using Npgsql;
using Shopper.Persistence;

namespace Shopper.Apps.Aster.Pages;

internal static class CreditNotes
{
    internal static async Task<IResult> DownloadAsync(Guid id, HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        var user = WebUser.Of(http);
        await using var db = await source.OpenConnectionAsync(ct);
        var copy = await db.FirstAsync(
            $"""
            SELECT n.pdf,n.sha256 FROM credit_note_receipt n JOIN refund r ON r.org_id=n.org_id AND r.id=n.refund_id
            WHERE n.org_id={user.OrgId} AND n.refund_id={id}
              AND (cardinality({user.Branches})=0 OR r.branch_id=ANY({user.Branches}))
            """,
            r => new { Pdf = r.GetFieldValue<byte[]>(0), Hash = r.GetString(1) },
            ct
        );
        http.Response.Headers.CacheControl = "private, no-store";
        if (copy is null)
            return Results.NotFound();
        return Convert.ToHexStringLower(SHA256.HashData(copy.Pdf)) == copy.Hash
            ? Results.File(copy.Pdf, "application/pdf", $"credit-note-{id}.pdf")
            : Results.StatusCode(StatusCodes.Status409Conflict);
    }
}
