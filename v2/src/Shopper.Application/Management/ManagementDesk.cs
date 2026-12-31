using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

/// <summary>Both clients select from the same authorized tasks. The server rebuilds the action under the command lock.</summary>
public sealed partial class ManagementDesk(
    NpgsqlDataSource source,
    CommandRunner commands,
    Billing.BillingCheckout checkout,
    Shopper.Application.Verification.PublicSite site,
    Payments.MomoGateways gateways,
    Store.TextService texts
)
{
    public async Task<DeskView> ReadAsync(
        CommandContext context,
        string? section,
        string? search,
        string? day,
        int? page,
        CancellationToken ct,
        int? days = null
    )
    {
        if (page is < 0 or > 100000 || search?.Length > 200)
            throw new RuleException("MALFORMED", "Use a shorter search or return to the first page.");
        await using var db = await source.OpenConnectionAsync(ct);
        var access = await OpenAsync(db, context, ct);
        return await access.ViewAsync(
            section,
            search?.Trim() ?? "",
            string.IsNullOrEmpty(day) ? Accra.Day(DateTimeOffset.UtcNow) : Desk.Date(day),
            page ?? 0,
            null,
            ct,
            days ?? 30
        );
    }

    public async Task<DeskResult> SubmitAsync(CommandContext context, DeskEdit edit, CancellationToken ct)
    {
        var import = edit is { Section: "catalogue", Action: "import", Id: "" };
        if (
            edit.RequestId.Version != 7
            || edit.Values.Count > 30
            || edit.Values.Any(p => p.Value is null || p.Value.Length > (import && p.Key == "rows" ? 50000 : 500))
            || string.IsNullOrEmpty(edit.Section)
            || edit.Id.Length > 100
        )
            throw new RuleException("MALFORMED", "Check the information and try again.");
        // A full history check must not hold the shop's write lock while the tills are trading.
        if (edit is { Section: "integrity", Action: "verify", Id: "" })
        {
            await using var db = await source.OpenConnectionAsync(ct);
            await using var snapshot = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            var desk = await OpenAsync(db, context, ct);
            await desk.ValidateAsync(edit, ct);
            return await desk.VerifyAsync(ct);
        }
        try
        {
            return await commands.RunAsync<DeskResult?>(
                "management.change",
                context,
                async scope =>
                {
                    var desk = await OpenAsync(scope.Db, context, ct);
                    scope.Context = context with { Role = desk.Role };
                    if (!desk.Sections.Any(s => s.Value == edit.Section))
                        throw Desk.Denied();
                    var sensitive =
                        edit is { Section: "staff", Action: "pin" } or { Section: "kyc", Action: "verify" or "identify" };
                    var digest = CanonicalJson.Hash(JsonSerializer.SerializeToNode(edit, ContractsJson.Default.DeskEdit)!);
                    var prior = await scope.Db.FirstAsync(
                        $"""
                        SELECT actor_id={context.ActorId},url,digest,code_rejected FROM management_request
                        WHERE org_id={scope.OrgId} AND id={edit.RequestId}
                        """,
                        r => new
                        {
                            SameActor = r.GetBoolean(0),
                            Url = r.Text(1),
                            Digest = r.GetString(2),
                            Rejected = r.GetBoolean(3),
                        },
                        ct
                    );
                    if (prior is not null)
                        return prior.SameActor && (sensitive ? PasswordHash.Verify(prior.Digest, digest) : prior.Digest == digest)
                            ? new Outcome<DeskResult?>(prior.Rejected ? null : new("Already saved.", prior.Url), null)
                            : throw Desk.Conflict();
                    var action = await desk.ValidateAsync(import ? edit with { Version = "" } : edit, ct);
                    string? url = null;
                    var rejected = false;
                    JsonObject? summary = null;
                    if (edit.Section == "billing")
                        url = await desk.CheckoutAsync(scope, edit, ct);
                    else if (edit.Section == "order-payments")
                    {
                        var recorded = await Orders.PaymentExceptions.AttestAsync(
                            scope,
                            Guid.Parse(edit.Id),
                            edit.Values["reference"],
                            ct
                        );
                        await scope.AuditAsync("order.refund.record", recorded, ct);
                    }
                    else
                    {
                        await OfficeAccess.RequireAsync(scope, ct);
                        if (import)
                        {
                            var batch = await desk.CheckBatchAsync(edit.Values["rows"], ct);
                            if (edit.Version == "")
                                return new Outcome<DeskResult?>(batch.Report, null);
                            if (edit.Version != batch.Report.Preview)
                                throw Desk.Conflict();
                            await desk.ImportAsync(scope, batch, ct);
                            summary = batch.Summary;
                        }
                        else if (edit is { Section: "kyc", Action: "verify" })
                            rejected = !await desk.VerifyCodeAsync(scope, edit, ct);
                        else
                            await desk.ApplyAsync(scope, edit, ct);
                    }
                    // A plain request checksum would retain a fast verifier for a short secret.
                    var proof = sensitive ? PasswordHash.Create(digest) : digest;
                    await scope.Db.ExecuteAsync(
                        $"""
                        INSERT INTO management_request(org_id,id,actor_id,digest,url,code_rejected)
                        VALUES({scope.OrgId},{edit.RequestId},{context.ActorId},{proof},{url},{rejected})
                        """,
                        ct
                    );
                    // Report the error after committing the attempt, its audit and the negative acknowledgement.
                    if (rejected)
                        return new Outcome<DeskResult?>(null, null);
                    var audit = new JsonObject
                    {
                        ["section"] = edit.Section,
                        ["action"] = edit.Action,
                        ["record"] = edit.Id,
                        ["requestId"] = edit.RequestId.ToString(),
                    };
                    if (summary is not null)
                        audit["batch"] = summary;
                    else if (edit.Section != "order-payments")
                        foreach (var field in action.Fields)
                            if (edit.Section != "kyc" || field.Key is "role" or "limit" or "sighted" or "type")
                                audit[field.Key] = edit.Values[field.Key];
                    return new Outcome<DeskResult?>(
                        new("Saved.", url),
                        new AuditDetails(audit)
                        {
                            Entity = edit.Section,
                            EntityId = Guid.TryParse(edit.Id, out var id) ? id : edit.RequestId,
                        }
                    );
                },
                ct
            ) ?? throw new RuleException("OTP_INVALID", "That code is incorrect. Check the latest text or request a new code.");
        }
        catch (PostgresException failed) when (failed.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new RuleException("CONFLICT", "This entry already exists. Refresh and check the existing record.");
        }
        catch (OverflowException)
        {
            throw new RuleException("MALFORMED", "That amount is too large. Check the entry.");
        }
    }
}
