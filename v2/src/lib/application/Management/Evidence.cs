using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed record BusinessDocument(Guid Id, string Key, int Size, string Hash);

internal sealed record BusinessEvidence(DeskOption[] Banks, List<BusinessDocument> Files);

public sealed partial class ManagementDesk
{
    public Task<KybGrant> IssueKybAsync(CommandContext context, KybUpload upload, CancellationToken ct)
    {
        if (
            upload.Size is < 5 or > KybUpload.Limit
            || upload.Sha256.Length != 64
            || !upload.Sha256.All(char.IsAsciiHexDigitLower)
        )
            throw new RuleException("MALFORMED", "Choose a PDF up to 5 MiB and supply its SHA-256 digest.");
        return commands.RunAsync<KybGrant>(
            "asset.kyb.issue",
            context,
            async scope =>
            {
                var desk = await OpenAsync(scope.Db, context, ct);
                if (!desk.ReviewOffice || !desk.Sections.Any(s => s.Value == "kyb"))
                    throw Desk.Denied();
                scope.Context = context with { Role = desk.Role };
                await OfficeAccess.RequireAsync(scope, ct);
                var id = Guid.CreateVersion7();
                var key = $"receipts/kyb/{id}";
                var url = await objects.SignAsync($"{scope.OrgId}/{key}", DateTimeOffset.UtcNow.AddMinutes(5));
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO asset(org_id,id,purpose,visibility,bucket,key,file_name,content_type,size_bytes,sha256,actor_id)
                    VALUES ({scope.OrgId},{id},'kyb_document','private','receipts',{key},'evidence.pdf','application/pdf',
                      {upload.Size},{upload.Sha256},{desk.Actor})
                    """,
                    ct
                );
                return new(
                    new(id, url),
                    new AuditDetails(new JsonObject { ["size"] = upload.Size }) { Entity = "asset", EntityId = id }
                );
            },
            ct
        );
    }

    // Never hold the shop's write lock while waiting for the bank directory or private documents.
    private async Task<BusinessEvidence?> EvidenceAsync(CommandContext context, DeskEdit edit, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var desk = await OpenAsync(db, context, ct);
        if (!desk.ReviewOffice || !desk.Sections.Any(s => s.Value == "kyb"))
            throw Desk.Denied();
        if (
            await db.FirstAsync(
                $"SELECT true FROM management_request WHERE org_id={desk.Org} AND id={edit.RequestId}",
                r => r.GetBoolean(0),
                ct
            )
        )
            return null;
        var references = edit.Action switch
        {
            "send" => await db.FirstAsync(
                $"""
                SELECT ARRAY(SELECT d->>'assetId' FROM jsonb_array_elements(documents) d UNION ALL
                  SELECT d->>'cardAssetId' FROM jsonb_array_elements(directors) d)
                FROM kyb_case WHERE org_id={desk.Org} AND id::text={edit.Id} AND xmin::text={edit.Version} AND status='draft'
                """,
                r => r.GetFieldValue<string[]>(0),
                ct
            ) ?? throw Desk.Conflict(),
            "draft" => [File("registrationAssetId"), File("tinAssetId")],
            "director" => [File("cardAssetId")],
            "submit" => [File("cardAssetId"), File("registrationAssetId"), File("tinAssetId")],
            "remove" => Array.Empty<string>(),
            _ => throw Desk.Denied(),
        };
        string File(string field) => edit.Values.GetValueOrDefault(field) ?? throw InvalidEvidence();
        var ids = references
            .Select(value =>
                Guid.TryParseExact(value, "D", out var id) && id.Version == 7 && id.ToString() == value
                    ? id
                    : throw InvalidEvidence()
            )
            .ToArray();
        if (ids.Length == 0)
            return new([], []);
        var documents = await db.QueryAsync(
            $"""
            SELECT id,key,size_bytes,sha256 FROM asset WHERE org_id={desk.Org} AND id=ANY({ids}) AND purpose='kyb_document'
              AND key='receipts/kyb/'||id::text AND content_type='application/pdf' AND size_bytes BETWEEN 5 AND {KybUpload.Limit}
              AND (actor_id={desk.Actor} OR verified_sha256=sha256)
            """,
            r => new BusinessDocument(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetString(3)),
            ct
        );
        await db.CloseAsync();
        if (documents.Count != ids.Length)
            throw InvalidEvidence();
        var banks = edit.Action == "director" ? [] : await paystack.SettlementBanksAsync(ct);
        if (banks.Length == 0 && edit.Action != "director")
            throw new RuleException(
                "CONFLICT",
                "The payout bank directory is unavailable. Try again when Paystack is connected."
            );
        await Task.WhenAll(
            documents.Select(async document =>
            {
                try
                {
                    var bytes = await objects.ReadAsync($"{desk.Org}/{document.Key}", document.Size, ct);
                    if (
                        bytes.Length != document.Size
                        || !bytes.AsSpan().StartsWith("%PDF-"u8)
                        || Convert.ToHexStringLower(SHA256.HashData(bytes)) != document.Hash
                    )
                        throw InvalidEvidence();
                }
                catch (Exception error)
                    when (error is HttpRequestException or IOException or RuleException { Code: "CONFLICT" }
                        || error is OperationCanceledException && !ct.IsCancellationRequested
                    )
                {
                    throw InvalidEvidence();
                }
            })
        );
        return new(banks, documents);
    }

    private static RuleException InvalidEvidence() =>
        new("MALFORMED", "Use a separate PDF for each document. A file is missing, has changed or could not be verified.");
}
