using System.Text.Json.Nodes;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

/// <param name="Id">Chosen by the page, so a form sent twice moves the cash once.</param>
/// <param name="ShiftId">The shift the page was showing. A tab left open since an earlier one is refused.</param>
public sealed record ShiftMove(Guid Id, Guid ShiftId, string Kind, long Amount, string? Reason)
{
    public const string Drop = "drop";
    public const string NoSale = "no_sale";
}

/// <summary>Opening a browser register's drawer for the day, and every time it opens without a sale.</summary>
public sealed class BrowserShifts(CommandRunner commands, string appVersion)
{
    private const int LongestReason = 200;

    public Task<Guid> OpenAsync(Cashier cashier, long cash, CancellationToken ct) =>
        commands.RunAsync(
            "shift.open",
            cashier.Context(appVersion),
            async scope =>
            {
                await ShiftBook.AuthorizeAsync(scope, cashier, Permissions.OpenShift, ct);
                if (cash is < 0 or > Money.Max || cash % Money.Pesewa != 0)
                    throw new RuleException("AMOUNT_INVALID", "Enter the cash in the drawer, for example 200.00.");
                if (await ShiftBook.FindAsync(scope.Db, cashier.Register, ct) is not null)
                    throw new RuleException("SHIFT_OPEN", "This register already has an open shift.");
                var id = await ShiftBook.InsertAsync(scope, cashier, cash, ct);
                return new Outcome<Guid>(id, ShiftBook.Opened(id, cash, false));
            },
            ct
        );

    /// <summary>Cash taken out to the safe, or the drawer opened without a sale. Both are written down with who and why.</summary>
    public Task MoveAsync(Cashier cashier, ShiftMove move, CancellationToken ct)
    {
        var reason = move.Reason?.Trim() is { Length: > 0 } typed ? typed : null;
        switch (move.Kind)
        {
            case ShiftMove.Drop when move.Amount is <= 0 or > Money.Max || move.Amount % Money.Pesewa != 0:
                throw new RuleException("AMOUNT_INVALID", "Enter the cash taken out, for example 200.00.");
            case ShiftMove.NoSale when reason is null:
                throw new RuleException("REASON_REQUIRED", "Say why the drawer is opened.");
            case ShiftMove.NoSale when move.Amount != 0:
            case not (ShiftMove.Drop or ShiftMove.NoSale):
                throw new RuleException("MALFORMED", "Choose a cash drop or a no-sale.");
        }
        if (reason?.Length > LongestReason)
            throw new RuleException("REASON_REQUIRED", $"Keep the reason under {LongestReason} characters.");
        return commands.RunAsync(
            move.Kind == ShiftMove.Drop ? "shift.drop" : "shift.nosale",
            cashier.Context(appVersion) with
            {
                Reason = reason,
            },
            async scope =>
            {
                await ShiftBook.AuthorizeAsync(scope, cashier, Permissions.OpenShift, ct);
                var made = await scope.Db.FirstAsync(
                    $"""
                    SELECT shift_id, kind, amount, reason, actor_id FROM browser_shift_movement
                    WHERE org_id = {scope.OrgId} AND id = {move.Id}
                    """,
                    r => (Guid.Empty != r.GetGuid(0), (r.GetGuid(0), r.GetString(1), r.GetInt64(2), r.Text(3), r.GetGuid(4))),
                    ct
                );
                if (made.Item1)
                    return made.Item2 == (move.ShiftId, move.Kind, move.Amount, reason, cashier.UserId)
                        ? new Outcome<bool>(true, null)
                        : throw new RuleException("CONFLICT", "Something else was already recorded from this form.");
                var shift = await ShiftBook.FindAsync(scope.Db, cashier.Register, ct);
                if (shift?.Id != move.ShiftId)
                    throw new RuleException("SHIFT_CHANGED", "That shift is closed. Look at the current one.");
                if (!shift.IsOpen)
                    throw new RuleException("SHIFT_COUNTED", "The drawer is already counted. Close that shift first.");
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO browser_shift_movement (id, org_id, shift_id, kind, amount, reason, actor_id, at)
                    VALUES ({move.Id}, {scope.OrgId}, {shift.Id}, {move.Kind}, {move.Amount}, {reason}, {cashier.UserId},
                      {IsoTime.Truncate(DateTimeOffset.UtcNow)})
                    """,
                    ct
                );
                var payload = new JsonObject
                {
                    ["movementId"] = move.Id.ToString(),
                    ["amount"] = move.Amount,
                    ["reason"] = reason,
                };
                return new Outcome<bool>(true, ShiftBook.About(shift.Id, payload));
            },
            ct
        );
    }
}
