using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Assets;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Platform;

public sealed record ReviewDocument(Guid Id, string Kind, string? Director, string? CardEnd, string? Expires);

public sealed record EvidenceFile(byte[] Bytes, string Type, string Name);

public sealed record ReviewCheck(string Name, bool Passed, string? Reason);

public sealed record ReviewFile(
    string Status,
    int Version,
    string? Name,
    string? Registration,
    string? TinEnd,
    string? BankEnd,
    DateOnly? Expires,
    string? Note,
    string? Bank,
    DateTimeOffset? Submitted,
    DateTimeOffset? Decided,
    bool Payouts,
    List<ReviewCheck> Checks,
    List<ReviewDocument> Documents
);

public sealed record ReviewForm(int Version, string? Decision, string? Note = null);

public sealed class BusinessReviews(ConsoleAccess access, NpgsqlDataSource source, IReceiptObjects objects)
{
    internal async Task<ReviewFile?> ReadAsync(NpgsqlConnection db, Guid org, CancellationToken ct)
    {
        var file = await db.FirstAsync(
            $"""
            SELECT status,version,business_name,registration_number,right(tin,4),right(settlement_account,4),expires_on,decision_note,
              settlement_bank,submitted_at,decided_at,subaccount_code IS NOT NULL
            FROM kyb_case WHERE org_id={org} AND status NOT IN ('draft','submitted')
            """,
            r => new ReviewFile(
                r.GetString(0),
                r.GetInt32(1),
                r.Text(2),
                r.Text(3),
                r.Text(4),
                r.Text(5),
                r.Maybe<DateOnly>(6),
                r.Text(7),
                r.Text(8),
                r.Maybe<DateTimeOffset>(9),
                r.Maybe<DateTimeOffset>(10),
                r.GetBoolean(11),
                [],
                []
            ),
            ct
        );
        return file is null
            ? null
            : file with
            {
                Checks = await db.QueryAsync(
                    $"""
                    SELECT c->>'check', (c->>'ok')::boolean, c->>'reason'
                    FROM kyb_case k CROSS JOIN LATERAL jsonb_array_elements(k.checks) c
                    WHERE k.org_id={org} AND k.version={file.Version}
                    """,
                    r => new ReviewCheck(r.GetString(0), r.GetBoolean(1), r.Text(2)),
                    ct
                ),
                Documents = await db.QueryAsync(
                    $"""
                    SELECT a.id,ref.kind,ref.director,ref.card,ref.expires FROM kyb_case k CROSS JOIN LATERAL (
                        SELECT d->>'assetId' id,d->>'kind' kind,NULL AS director,NULL AS card,d->>'expiresOn' expires
                        FROM jsonb_array_elements(k.documents) d
                        UNION ALL SELECT d->>'cardAssetId','director_card',d->>'name',right(d->>'ghanaCard',4),d->>'cardExpiresOn'
                        FROM jsonb_array_elements(k.directors) d
                    ) ref JOIN asset a ON a.org_id=k.org_id AND a.id::text=ref.id AND a.purpose='kyb_document'
                    WHERE k.org_id={org} AND k.version={file.Version}
                    """,
                    r => new ReviewDocument(r.GetGuid(0), r.GetString(1), r.Text(2), r.Text(3), r.Text(4)),
                    ct
                ),
            };
    }

    public async Task<EvidenceFile?> DocumentAsync(string slug, Guid id, int version, CancellationToken ct)
    {
        var org = await access.FindAsync(slug, ct);
        await using var db = await source.OpenConnectionAsync(ct);
        var file = await db.FirstAsync(
            $"""
            SELECT a.size_bytes,a.sha256,a.key,a.content_type,ref.kind
            FROM asset a JOIN kyb_case k ON k.org_id=a.org_id
            CROSS JOIN LATERAL (
                SELECT d->>'assetId' id,d->>'kind' kind FROM jsonb_array_elements(k.documents) d
                UNION ALL SELECT d->>'cardAssetId','director_card' FROM jsonb_array_elements(k.directors) d
            ) ref
            WHERE a.org_id={org} AND a.id={id} AND a.purpose='kyb_document' AND a.key={$"receipts/kyb/{id}"}
              AND a.size_bytes BETWEEN 1 AND 5242880 AND k.version={version} AND k.status='in_review'
              AND ref.id=a.id::text AND ref.kind IN ('director_card','registration_certificate','tin_certificate')
            """,
            r => new
            {
                Size = r.GetInt32(0),
                Hash = r.GetString(1),
                Key = r.GetString(2),
                Type = r.GetString(3),
                Kind = r.GetString(4),
            },
            ct
        );
        if (file is null)
            return null;
        var bytes = await objects.ReadAsync($"{org}/{file.Key}", file.Size, ct);
        if (bytes.Length != file.Size || Convert.ToHexStringLower(SHA256.HashData(bytes)) != file.Hash)
            return null;
        var extension = file.Type switch
        {
            "application/pdf" when bytes.AsSpan().StartsWith("%PDF-"u8) => "pdf",
            "image/jpeg" when bytes is [0xff, 0xd8, 0xff, ..] => "jpg",
            "image/png" when bytes is [0x89, 80, 78, 71, 13, 10, 26, 10, ..] => "png",
            _ => null,
        };
        return extension is null ? null : new EvidenceFile(bytes, file.Type, $"{file.Kind}-{id}.{extension}");
    }

    public Task DecideAsync(CommandContext staff, string slug, ReviewForm form, CancellationToken ct) =>
        access.ChangeAsync(
            staff,
            slug,
            ConsoleAccess.Review,
            "kyb.decide",
            "platform.kyb.decide",
            async scope =>
            {
                var note = form.Note?.Trim();
                if (
                    form.Decision is not ("approved" or "rejected")
                    || note?.Length > 1000
                    || (form.Decision == "rejected" && string.IsNullOrEmpty(note))
                )
                    throw new RuleException("DECISION", "Choose a decision. A rejection needs a reason for the owner.");
                var id = scope.OrgId;
                var key = $"kyb-{id}-{form.Version}";
                if (
                    await scope.Db.FirstAsync(
                        $"""
                        SELECT true FROM workflow_run WHERE org_id={id} AND type='kyb' AND status IN ('running','waiting')
                          AND engine IS DISTINCT FROM 'runwick'
                        """,
                        r => r.GetBoolean(0),
                        ct
                    )
                )
                    throw new RuleException("workflow_exists", "The previous service still owns this review.");
                var changed = await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE kyb_case SET status={form.Decision},reviewer_id={staff.ActorId.ToString()},decision_note={note},decided_at=now()
                    WHERE org_id={id} AND version={form.Version} AND status='in_review'
                      AND ({form.Decision}='rejected' OR (expires_on IS NULL OR expires_on>current_date))
                    """,
                    ct
                );
                if (changed == 0)
                    throw new RuleException(
                        "STALE",
                        "This submission has changed, expired or already been decided. Reload the case."
                    );
                var started = await scope.ClaimAsync(key, "kyb", ct);
                scope.Stage(new CaseMoved(id, "kyb", id, key, !started));
                return new JsonObject { ["decision"] = form.Decision, ["version"] = form.Version };
            },
            ct
        );
}
