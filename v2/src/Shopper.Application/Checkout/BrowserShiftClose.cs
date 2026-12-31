using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Audit;
using Shopper.Domain.Sales;
using Shopper.Domain.Shifts;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

/// <summary>
/// Closing a browser register's shift. The count is taken blind and only once, so nobody can adjust it to fit; a large
/// difference then waits for a manager.
/// </summary>
public sealed class BrowserShiftClose(CommandRunner commands, NpgsqlDataSource source, string appVersion)
{
    // shortcut: every browser register allows 5.00 either way on each kind of money, v1's default. A shop with its own
    // limit keeps it on each till; move it to the shop's settings when one asks for the same in the browser.
    public const long Threshold = 50_000;

    /// <summary>Records the count, and closes the shift when it agrees closely enough.</summary>
    /// <returns>The closed shift, or null when a manager has to approve the difference.</returns>
    public Task<Guid?> CountAsync(Cashier cashier, Guid shiftId, DrawerTally tally, CancellationToken ct)
    {
        var declared = tally.Declare();
        var declaration = JsonSerializer.SerializeToNode(declared, DomainJson.Default.DrawerCount)!;
        return commands.RunAsync(
            "shift.declare",
            cashier.Context(appVersion),
            async scope =>
            {
                await ShiftBook.AuthorizeAsync(scope, cashier, Permissions.OpenShift, ct);
                if (await ShiftRecords.IsClosedAsync(scope, cashier, shiftId, ct))
                    return new Outcome<Guid?>(shiftId, null);
                var shift = await CurrentAsync(scope, cashier, shiftId, ct);
                if (!shift.IsOpen)
                    return CanonicalJson.Write(JsonNode.Parse(shift.Declaration!)) == CanonicalJson.Write(declaration)
                        ? new Outcome<Guid?>(null, null)
                        : throw new RuleException("SHIFT_COUNTED", "The drawer is already counted, and is counted once.");
                await RefuseUnfinishedAsync(scope, cashier, ct);
                await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE browser_shift SET status = 'declared', declaration = {declaration}, variance_threshold = {Threshold},
                      updated_at = now() WHERE org_id = {scope.OrgId} AND id = {shift.Id}
                    """,
                    ct
                );
                var totals = await ShiftBook.TotalsAsync(scope.Db, scope.OrgId, shift, ct);
                var judged = totals.Compare(declared.Cash, declared.Card, declared.Momo, Threshold);
                var audit = new JsonObject
                {
                    ["declared"] = declaration.DeepClone(),
                    ["approvalRequired"] = judged.ApprovalRequired,
                };
                await scope.AuditAsync("shift.declare", ShiftBook.About(shift.Id, audit), ct);
                if (judged.ApprovalRequired)
                    return new Outcome<Guid?>(null, null);
                await ShiftRecords.CloseAsync(scope, cashier, shift, totals, declared, judged, null, appVersion, ct);
                return new Outcome<Guid?>(shift.Id, null);
            },
            ct
        );
    }

    /// <summary>Closes a counted shift on a manager's PIN. Someone who may approve still types their own.</summary>
    public async Task<Guid> CloseAsync(Cashier cashier, Guid shiftId, Guid? managerId, string? pin, CancellationToken ct)
    {
        var context = cashier.Context(appVersion);
        if (managerId is { } manager)
            await ManagerPins.RequireAsync(
                commands,
                source,
                "shift.approve",
                context,
                (manager, pin),
                ShiftBook.About(shiftId, []),
                ct
            );
        return await commands.RunAsync(
            "shift.close",
            context with
            {
                ApproverId = managerId,
            },
            async scope =>
            {
                await ShiftBook.AuthorizeAsync(scope, cashier, Permissions.OpenShift, ct);
                if (await ShiftRecords.IsClosedAsync(scope, cashier, shiftId, ct))
                    return new Outcome<Guid>(shiftId, null);
                var shift = await CurrentAsync(scope, cashier, shiftId, ct);
                if (shift.Declared is not { } declared)
                    throw new RuleException("SHIFT_OPEN", "Count the drawer first.");
                if (managerId is not { } approver)
                    throw new RuleException("APPROVAL_REQUIRED", "A manager has to approve this difference.");
                if (!await ShiftBook.HoldsAsync(scope.Db, cashier, approver, Permissions.ApproveShift, ct))
                    throw new RuleException("APPROVAL_REFUSED", "This person may not approve a shift here.");
                var totals = await ShiftBook.TotalsAsync(scope.Db, scope.OrgId, shift, ct);
                var judged = totals.Compare(declared.Cash, declared.Card, declared.Momo, shift.Threshold!.Value);
                await ShiftRecords.CloseAsync(scope, cashier, shift, totals, declared, judged, approver, appVersion, ct);
                return new Outcome<Guid>(shift.Id, null);
            },
            ct
        );
    }

    private static async Task<BrowserShift> CurrentAsync(
        CommandScope scope,
        Cashier cashier,
        Guid shiftId,
        CancellationToken ct
    ) =>
        await ShiftBook.FindAsync(scope.Db, cashier.Register, ct) is { } shift && shift.Id == shiftId
            ? shift
            : throw new RuleException("SHIFT_CHANGED", "This register is on another shift now. Look at the current one.");

    /// <summary>Money already on an unfinished sale is in the drawer but in no sale, so the count could not agree.</summary>
    private static async Task RefuseUnfinishedAsync(CommandScope scope, Cashier cashier, CancellationToken ct)
    {
        string[] dead = [MomoStatus.Failed, MomoStatus.Expired];
        var busy = await scope.Db.FirstAsync(
            $"""
            SELECT EXISTS (SELECT 1 FROM register_basket b, jsonb_array_elements(b.tenders) t
              WHERE b.org_id = {scope.OrgId} AND b.device_id = {cashier.Register.DeviceId} AND b.sold_at IS NULL
                AND (t->>'kind' <> {TenderKinds.Momo} OR EXISTS (SELECT 1 FROM payment p WHERE p.org_id = b.org_id
                  AND p.reference = t->>'reference' AND p.status <> ALL({dead}))))
            """,
            r => r.GetBoolean(0),
            ct
        );
        if (busy)
            throw new RuleException(
                "SHIFT_BUSY",
                "A sale at this register is part paid, perhaps a held one. Finish it or take its payments off first."
            );
    }
}
