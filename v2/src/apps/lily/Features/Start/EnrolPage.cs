using Shopper.Desktop.Registers;
using Shopper.Sync;

namespace Shopper.Desktop.Features.Start;

/// <summary>Joins this computer to a shop. Seen once in a till's life, by whoever installs it.</summary>
public sealed partial class EnrolPage(RegisterHome home, Action<RegisterFile> joined, Action manage) : TillPage
{
    private const int CodeLength = 6;
    private readonly TextEditor _server = new();
    private readonly TextEditor _code = new() { MaxLength = CodeLength, Filter = TextFilter.Number };
    private readonly TextEditor _name = new() { MaxLength = 40 };
    private string? _serverProblem;
    private string? _codeProblem;
    private string? _nameProblem;

    protected override void Render()
    {
        using (Content("Set up this till").Pad(24).ItemsCenter().ScrollY())
        using (Column().Width(420).Gap(20).Margin(new Edges(Top: 48)))
        {
            Icon(Look.Receipt, role: Role.Decoration).Size(40).TextColor(Colors.AccentText);
            using (Column().Gap(6))
            {
                Text("Set up this till").Title().Bold();
                Text("In the back office, open Tills and get a code. It works once, for ten minutes.").Muted().Wrap();
            }
            ProblemBanner();
            using (Field("Shop’s address", _serverProblem, "As shown beside the code", id: "server"))
                Entry(_server, "server", "https://shop.local").OnKey(Keys.Enter, JoinCommand);
            using (Field("Code", _codeProblem, id: "code"))
                Entry(_code, "code", "000000").OnKey(Keys.Enter, JoinCommand);
            using (Field("Name of this till", _nameProblem, "Printed on its receipts", id: "name"))
                Entry(_name, "name", "Front counter").OnKey(Keys.Enter, JoinCommand);
            Button(Busy ? "Setting up…" : "Set up this till", JoinCommand, ButtonKind.Primary)
                .FillWidth()
                .MinHeight(52)
                .Disabled(Busy);
            Shortcut(Keys.D1, KeyModifiers.Ctrl, ManageCommand);
            Button("Manage the shop instead", ManageCommand, ButtonKind.Ghost)
                .FillWidth()
                .MinHeight(48)
                .Tooltip("Ctrl+1")
                .Disabled(Busy);
        }
    }

    [Command]
    private void Manage()
    {
        if (!Busy)
            manage();
    }

    [Command]
    private async void Join()
    {
        var address = ServerTrust.Address(_server.Value, allowShop: true);
        _serverProblem = address is null ? "Type the address as shown, starting with https://" : null;
        _codeProblem = _code.Value.Length == CodeLength ? null : "Type all six digits.";
        _nameProblem = string.IsNullOrWhiteSpace(_name.Value) ? "Give this till a name." : null;
        if (address is null || _codeProblem is not null || _nameProblem is not null)
        {
            Focus(
                address is null ? "server"
                : _codeProblem is not null ? "code"
                : "name"
            );
            return;
        }
        await OnceAsync(async () => joined(await Enrolment.JoinAsync(home, address, _code.Value, _name.Value)));
    }
}
