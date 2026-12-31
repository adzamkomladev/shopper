using Shopper.Application.Reports;
using Shopper.Domain.Access;

namespace Shopper.Apps.Aster.Pages;

public sealed record StoreDayForm(Guid StoreId, DateOnly Day);

public sealed record ScheduleResult(bool Started);

internal static class Schedules
{
    internal static void MapSchedules(this RouteGroupBuilder pages)
    {
        pages.MapPost("/reports/days/start", StartAsync).Needs("store.write");
        pages.MapPost("/customers/statements/schedule", SetAsync).Needs(Permissions.ManageCustomers);
    }

    private static async Task<IResult> StartAsync(StoreDayForm form, HttpContext http, StoreDays days, CancellationToken ct) =>
        Reply(await days.StartAsync(WebUser.Of(http).Context(), form.StoreId, form.Day, ct));

    private static async Task<IResult> SetAsync(
        StatementSettings form,
        HttpContext http,
        StatementSchedule statements,
        CancellationToken ct
    ) => Reply(await statements.SetAsync(WebUser.Of(http).Context(), form, ct));

    private static IResult Reply(bool started) => Results.Json(new ScheduleResult(started), PagesJson.Default.ScheduleResult);
}
