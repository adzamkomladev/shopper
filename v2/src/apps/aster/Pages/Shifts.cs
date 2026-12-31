using System.Text.Json;
using Npgsql;
using Shopper.Application.Checkout;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Shifts;
using Shopper.Persistence;

namespace Shopper.Apps.Aster.Pages;

public sealed record MovementRow(string Kind, long Amount, string? Reason, string By, DateTimeOffset At);

/// <param name="Variances">Only report readers see variances while a manager is needed.</param>
public sealed record ShiftView(
    Guid Id,
    DateTimeOffset OpenedAt,
    string OpenedBy,
    long Float,
    IReadOnlyList<MovementRow> Movements,
    bool Counted,
    IReadOnlyList<TenderVariance>? Variances
);

public sealed record ClosedShift(Guid Id, DateTimeOffset ClosedAt, string ClosedBy, long Variance);

/// <param name="Totals">The X report, when it is asked for by someone who may read reports.</param>
/// <param name="Closed">This register's last closed shifts.</param>
public sealed record ShiftsPage(
    RegisterView? Register,
    IReadOnlyList<BranchChoice> Branches,
    ShiftView? Shift,
    ShiftTotals? Totals,
    bool MayReadTotals,
    IReadOnlyList<Manager> Managers,
    IReadOnlyList<int> Faces,
    IReadOnlyList<ClosedShift> Closed
) : IInertiaPage
{
    public static string Component => "shifts";

    internal static async Task<IResult> Handle(
        bool? x,
        HttpContext http,
        BrowserRegister registers,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var user = WebUser.Of(http);
        if (await registers.ScopeAsync(http, user, ct) is not { } register)
        {
            var branches = user.Permissions.Contains(Permissions.EnrollDevice)
                ? await BranchChoice.AllAsync(source, user.OrgId, user.Branches, ct)
                : [];
            return Render(new ShiftsPage(null, branches, null, null, false, [], [], []));
        }
        var cashier = await registers.CashierAsync(http, user, ct);
        var reads = user.Permissions.Contains(Permissions.ReadReports);
        await using var db = await source.OpenConnectionAsync(ct);
        var shift = await ShiftBook.FindAsync(db, register, ct);
        var declared = shift?.Declared;
        var totals =
            shift is not null && reads && (declared is not null || x == true)
                ? await ShiftBook.TotalsAsync(db, user.OrgId, shift, ct)
                : null;
        return Render(
            new ShiftsPage(
                await CheckoutPage.DescribeAsync(source, register, ct),
                [],
                shift is null ? null : await DescribeAsync(db, user.OrgId, shift, declared is null ? null : totals, ct),
                totals,
                reads,
                declared is null ? [] : await ManagerPins.ListAsync(db, cashier, Permissions.ApproveShift, ct),
                DrawerCount.Faces,
                CanReadClosed(user) ? await ClosedAsync(db, user.OrgId, register.DeviceId, ct) : []
            )
        );
    }

    internal static bool CanReadClosed(WebUser user) =>
        user.Permissions.Contains(Permissions.ReadReports) || user.Permissions.Contains(Permissions.ReadShifts);

    private static async Task<ShiftView> DescribeAsync(
        NpgsqlConnection db,
        Guid orgId,
        BrowserShift shift,
        ShiftTotals? counted,
        CancellationToken ct
    )
    {
        var movements = await ShiftBook.MovementsAsync(db, orgId, shift.Id, ct);
        var names = await NamesAsync(db, orgId, [shift.OpenedBy, .. movements.Select(m => m.ActorId)], ct);
        var declared = shift.Declared;
        return new ShiftView(
            shift.Id,
            shift.OpenedAt,
            names[shift.OpenedBy],
            shift.Float,
            [.. movements.Select(m => new MovementRow(m.Kind, m.Amount, m.Reason, names[m.ActorId], m.At))],
            declared is not null,
            counted?.Compare(declared!.Cash, declared.Card, declared.Momo, shift.Threshold!.Value).Variances
        );
    }

    internal static async Task<Dictionary<Guid, string>> NamesAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid[] ids,
        CancellationToken ct
    ) =>
        new(
            await db.QueryAsync(
                $"""SELECT id, name FROM "user" WHERE org_id = {orgId} AND id = ANY({ids})""",
                r => KeyValuePair.Create(r.GetGuid(0), r.GetString(1)),
                ct
            )
        );

    private static Task<List<ClosedShift>> ClosedAsync(NpgsqlConnection db, Guid orgId, Guid deviceId, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT s.id, s.closed_at, u.name, s.declared_cash - s.expected_cash FROM shift s
            JOIN "user" u ON u.org_id = s.org_id AND u.id = s.closed_by
            WHERE s.org_id = {orgId} AND s.device_id = {deviceId} ORDER BY s.closed_at DESC LIMIT 10
            """,
            r => new ClosedShift(r.GetGuid(0), r.Time(1), r.GetString(2), r.GetInt64(3)),
            ct
        );
}

/// <summary>One closed shift, exactly as it was stored.</summary>
public sealed record ShiftPage(ZReport Report, string Branch, string OpenedBy, string ClosedBy, string? Approver) : IInertiaPage
{
    public static string Component => "shift";

    /// <summary>Report readers see their branches. Shift readers see the shifts of the register they stand at.</summary>
    internal static async Task<IResult> Handle(
        Guid id,
        HttpContext http,
        BrowserRegister registers,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var user = WebUser.Of(http);
        if (!ShiftsPage.CanReadClosed(user))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var here = (await registers.ScopeAsync(http, user, ct))?.DeviceId;
        var reads = user.Permissions.Contains(Permissions.ReadReports);
        await using var db = await source.OpenConnectionAsync(ct);
        var (report, branch) = await db.FirstAsync(
            $"""
            SELECT s.report::text, b.name FROM shift s JOIN branch b ON b.org_id = s.org_id AND b.id = s.branch_id
            WHERE s.org_id = {user.OrgId} AND s.id = {id} AND ({reads} OR s.device_id = {here})
              AND (cardinality({user.Branches}) = 0 OR s.branch_id = ANY({user.Branches}))
            """,
            r => (JsonSerializer.Deserialize(r.GetString(0), DomainJson.Default.ZReport), r.GetString(1)),
            ct
        );
        if (report is null)
            return Results.NotFound();
        Guid[] people = [report.OpenedBy, report.ClosedBy, report.ApproverId ?? report.ClosedBy];
        var names = await ShiftsPage.NamesAsync(db, user.OrgId, people, ct);
        return Render(
            new ShiftPage(
                report,
                branch,
                names[report.OpenedBy],
                names[report.ClosedBy],
                report.ApproverId is { } approver ? names[approver] : null
            )
        );
    }
}
