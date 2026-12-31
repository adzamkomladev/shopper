using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Access;

namespace Shopper.Desktop.Features.Start;

/// <summary>Counts what is in the drawer before the first sale, so the last count of the day has something to match.</summary>
public sealed partial class ShiftPage(Till till, Cashier cashier, Action opened, Action signOut, Action? manage) : TillPage
{
    private readonly TextEditor _float = new() { MaxLength = 10 };

    protected override void Render()
    {
        Typing = _float;
        var may = cashier.May(Permissions.OpenShift);
        using (Content("Open a shift").Pad(24).ItemsCenter().ScrollY())
        using (Column().Width(380).Gap(20).Margin(new Edges(Top: ByWidth(700, 8, 40))))
        {
            using (Column().Gap(6))
            {
                Text($"Good to see you, {cashier.Name.Split(' ')[0]}").Title().Bold();
                Text(
                        may
                            ? "Count the cash in the drawer, then open the shift."
                            : "This till has no open shift. Ask someone who may open one to sign in."
                    )
                    .Muted()
                    .Wrap();
            }
            if (may)
            {
                using (Field("Cash in the drawer, GH₵", Problem, id: "float"))
                    Entry(_float, "float", "0.00", 56).OnKey(Keys.Enter, OpenCommand);
                Keypad(decimals: true, height: 52);
                Button("Open the shift", OpenCommand, ButtonKind.Primary).FillWidth().MinHeight(56).Disabled(Busy);
            }
            using (Row().Gap(8))
            {
                if (manage is not null)
                {
                    Shortcut(Keys.D1, KeyModifiers.Ctrl, ManageCommand);
                    Button("Management", ManageCommand, ButtonKind.Ghost).MinHeight(48).Share().Tooltip("Ctrl+1");
                }
                Button("Sign out", LeaveCommand, ButtonKind.Ghost).MinHeight(48).Share();
            }
        }
    }

    [Command]
    private void Manage() => manage?.Invoke();

    [Command]
    private async void Open()
    {
        if (!Money.TryParse(_float.Value, out var cash))
        {
            // Empty is not the same as nothing: an empty drawer is counted too.
            Problem = "Type the amount. Type 0 when the drawer is empty.";
            Focus("float");
            return;
        }
        if (await OnceAsync(async () => await till.Shifts.OpenAsync(cashier, cash)))
            opened();
    }

    [Command]
    private void Leave() => signOut();
}
