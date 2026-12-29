using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Shifts;

namespace Shopper.Desktop.Selling;

/// <summary>A Z as it was stored, and whether the shop's server has it.</summary>
/// <param name="Status">"queued", "sent" or "rejected".</param>
public sealed record ClosedShift(ZReport Report, string Status, string? Reason);

public sealed partial class Shifts
{
    /// <summary>Takes cash out to the safe. Never limited by what the drawer should hold: that would tell the cashier.</summary>
    public Task DropAsync(Cashier cashier, long amount, string? reason)
    {
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.OpenShift, server);
        return commands.RunAsync("shift.drop", cashier.Actor(device), db =>
        {
            if (amount is <= 0 or > Money.Max || amount % Money.Pesewa != 0)
                throw new RuleException("AMOUNT_INVALID", "Enter the cash you are taking out, for example 200.00.");
            var why = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
            var shift = RequireOpen(db);
            var id = Guid.CreateVersion7();
            db.Execute(
                $"""
                INSERT INTO shift_movement (id, org_id, shift_id, kind, amount, reason, actor_id, session_id, at)
                VALUES ({id}, {register.OrgId}, {shift.Id}, {ShiftMovement.Drop}, {amount}, {why}, {cashier.UserId},
                  {cashier.Session.Id}, {at})
                """
            );
            var payload = new JsonObject
            {
                ["movementId"] = id.ToString(),
                ["amount"] = amount,
                ["reason"] = why,
            };
            return (0, new LocalAudit(payload, "shift", shift.Id));
        });
    }

    /// <summary>The last shifts closed here, as they were stored and never worked out again.</summary>
    public Task<List<ClosedShift>> ClosedAsync(Cashier cashier)
    {
        cashier.Require(Permissions.ReadShifts, clock.Read().Server);
        return store.ReadAsync(db =>
            db.Query(
                $"""
                SELECT report, blocked_reason,
                  CASE WHEN accepted_at IS NOT NULL THEN 'sent' WHEN blocked_code IS NOT NULL THEN 'rejected' ELSE 'queued' END
                FROM shift WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND status = 'closed'
                ORDER BY closed_at DESC, id DESC LIMIT 30
                """,
                r => new ClosedShift(
                    JsonSerializer.Deserialize(r.GetString(0), DomainJson.Default.ZReport)!,
                    r.GetString(2),
                    r.Text(1)
                )
            )
        );
    }
}
