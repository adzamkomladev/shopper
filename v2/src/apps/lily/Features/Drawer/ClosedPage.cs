using Shopper.Desktop.Selling;
using Shopper.Domain.Access;
using Shopper.Domain.Shifts;

namespace Shopper.Desktop.Features.Drawer;

/// <summary>What is left when a shift has closed: its Z, and a till that sells nothing until the next one opens.</summary>
public sealed partial class ClosedPage(Cashier cashier, ZReport report, Action next, Action signOut, Action? manage) : FiguresPage
{
    public void Open() => Focus("next");

    protected override void Render()
    {
        Shortcut(Keys.L, KeyModifiers.Ctrl | KeyModifiers.Shift, LeaveCommand);
        using (Content("Shift closed"))
        {
            using (Column().Grow().MinHeight(0).ScrollY().Pad(24).ItemsCenter())
            using (Column().FillWidth().MaxWidth(900).Gap(16))
            {
                Text("Shift closed").Title().Bold();
                Text(
                        $"Closed {report.ClosedAt:dd MMM yyyy · HH:mm}. The report is kept on this till and goes to the shop's server by itself."
                    )
                    .Muted()
                    .Wrap();
                if (cashier.May(Permissions.ReadShifts))
                    Figures(report);
            }
            Divider();
            using (Row().Pad(20).Gap(12).KeepSize().Fill(Colors.Surface))
            {
                Button("Sign out", LeaveCommand, ButtonKind.Ghost).MinHeight(56).Tooltip("Ctrl+Shift+L");
                if (manage is not null)
                {
                    Shortcut(Keys.D1, KeyModifiers.Ctrl, ManageCommand);
                    Button("Management", ManageCommand, ButtonKind.Ghost).MinHeight(56).Tooltip("Ctrl+1");
                }
                Spacer();
                Button("Open the next shift", NextCommand, ButtonKind.Primary, id: "next").MinHeight(56);
            }
        }
    }

    [Command]
    private void Next() => next();

    [Command]
    private void Manage() => manage?.Invoke();

    [Command]
    private void Leave() => signOut();
}
