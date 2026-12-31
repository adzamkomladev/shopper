using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Registers;

/// <summary>A restored register keeps its identity, receipt ranges and outbox. Only its server credential changes.</summary>
public sealed class Relocation(NpgsqlDataSource source, CommandRunner commands)
{
    public async Task<EnrollResponse> ClaimAsync(RelocateRequest request, string version, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var register = await db.FirstAsync(
            $"""
            SELECT d.org_id,d.branch_id,b.store_id,b.name,b.code,d.code FROM device d
            JOIN branch b ON b.org_id=d.org_id AND b.id=d.branch_id WHERE d.id={request.DeviceId}
            """,
            r => new
            {
                Org = r.GetGuid(0),
                Branch = r.GetGuid(1),
                Store = r.GetGuid(2),
                Name = r.GetString(3),
                Codes = new ReceiptCodes(r.GetString(4), r.GetString(5)),
            },
            ct
        );
        if (register is null || register.Org != request.OrgId || request.Code.Length is 0 or > 256)
            throw Invalid();
        await db.CloseAsync();
        var context = new CommandContext(register.Org, version) { DeviceId = request.DeviceId, BranchId = register.Branch };
        return await commands.RunAsync(
            "device.relocate",
            context,
            async scope =>
            {
                var device = request.DeviceId.ToString();
                var import = await scope.Db.FirstAsync(
                    $"""
                    SELECT id,status FROM archive_import WHERE org_id={scope.OrgId} ORDER BY created_at DESC,id DESC LIMIT 1 FOR UPDATE
                    """,
                    r => new { Id = r.GetGuid(0), Status = r.GetString(1) },
                    ct
                );
                if (import?.Status != "ready")
                    throw new RuleException("CONFLICT", "The shop is still importing. Try again once it is ready.");
                var changed = await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE archive_import SET relocations=jsonb_set(relocations,ARRAY[{device},'usedAt'],to_jsonb(now())),updated_at=now()
                    WHERE org_id={scope.OrgId} AND id={import.Id} AND relocations->{device}->>'usedAt' IS NULL
                      AND relocations->{device}->>'codeHash'={CanonicalJson.Sha256(request.Code)}
                      AND (relocations->{device}->>'expiresAt')::timestamptz>now()
                    """,
                    ct
                );
                if (changed != 1)
                    throw Invalid();
                var token = Enrollment.NewToken();
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO device_credential(org_id,device_id,token_hash)
                    VALUES({scope.OrgId},{request.DeviceId},{CanonicalJson.Sha256(token)})
                    ON CONFLICT(org_id,device_id) DO UPDATE SET token_hash=excluded.token_hash,revoked_at=NULL
                    """,
                    ct
                );
                var result = new EnrollResponse(
                    request.DeviceId,
                    register.Branch,
                    register.Store,
                    register.Name,
                    token,
                    register.Codes
                );
                return new Outcome<EnrollResponse>(
                    result,
                    new AuditDetails(new JsonObject { ["importId"] = import.Id.ToString() })
                    {
                        Entity = "device",
                        EntityId = request.DeviceId,
                    }
                );
            },
            ct
        );
    }

    private static RuleException Invalid() => new("INVALID_DEVICE", "This move code is invalid, expired or already used.");
}
