using Shopper.Contracts;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Sync;

namespace Shopper.Desktop.Features.Start;

/// <summary>Who is at the till? Pick a name, type a PIN. All of it works from the number keys.</summary>
public sealed partial class SignInPage(Till till, Action<Cashier> signedIn, Action manage) : TillPage
{
    private readonly TextEditor _pin = new()
    {
        MaxLength = 8,
        Filter = TextFilter.Number,
        KeepsUndo = false,
    };
    private IReadOnlyList<StaffMember>? _staff;
    private StaffMember? _who;

    public async void Open()
    {
        _pin.SetText("");
        Problem = null;
        await TryAsync(async () => _staff = await till.SignIn.StaffAsync());
        // The person who was here last is usually the one who comes back.
        _who = _staff?.FirstOrDefault(s => s.UserId == _who?.UserId) ?? (_staff is [var only] ? only : null);
        if (_who is not null)
            Focus("pin");
        Invalidate();
    }

    protected override void Render()
    {
        using (Content("Sign in").Direction(Axis.Row))
        {
            using (Column().Share().Pad(48).Gap(20).ScrollY())
            {
                using (Column().Gap(4))
                {
                    Text(till.Register.ShopName).Title().Bold();
                    Text($"{till.Register.RegisterName}, {till.Register.BranchName}").Muted();
                }
                Text("Who is at the till?").Lead().Bold().Margin(new Edges(Top: 16));
                People();
                if (till.Status.Server == ServerState.Offline && _staff is { Count: > 0 })
                    Text(
                            "The shop’s server cannot be reached, so only people who have already signed in on this till are listed."
                        )
                        .Muted()
                        .Wrap()
                        .MaxWidth(520);
                Shortcut(Keys.D1, KeyModifiers.Ctrl, ManageCommand);
                Button("Manage the shop with a password", ManageCommand, ButtonKind.Ghost)
                    .MinHeight(48)
                    .Tooltip("Ctrl+1")
                    .Disabled(Busy);
            }
            using (Column().Width(400).Pad(32).Gap(16).ScrollY().Justify(Justify.Center).Fill(Colors.Surface))
                Pin();
        }
    }

    private void People()
    {
        if (_staff is null)
        {
            for (var row = 0; row < 3; row++)
                Skeleton(id: row).Height(64).FillWidth().MaxWidth(520);
            return;
        }
        if (_staff.Count == 0)
        {
            Banner(
                NoticeKind.Info,
                "Nobody can sign in here yet. Connect this till to the shop’s server once, so it can learn who works here."
            );
            Button("Try again", AgainCommand).MinHeight(48);
            return;
        }
        using (ListBox(label: "Who is at the till?").Gap(8).MaxWidth(520))
            foreach (var person in _staff)
                using (
                    ListItem(person.UserId == _who?.UserId, PickCommand(person), id: person.UserId)
                        .MinHeight(64)
                        .PadX(16)
                        .Gap(14)
                        .ItemsCenter()
                        .Radius(10)
                        .Fill(person.UserId == _who?.UserId ? Colors.Tint(Colors.Accent) : Colors.Surface)
                        .Border(1, person.UserId == _who?.UserId ? Colors.Accent : Colors.Border)
                )
                {
                    Avatar(person.Name, Colors.Accent, 36, AvatarLook.Soft);
                    using (Column().Grow())
                    {
                        Text(person.Name).Bold();
                        Text(RoleOf(person.RoleName)).Small().Muted();
                    }
                    if (person.UserId == _who?.UserId)
                        Icon(Icons.Check, role: Role.Decoration).Size(18).TextColor(Colors.AccentText);
                }
    }

    private void Pin()
    {
        using (Field("PIN", Problem, _who?.Name, id: "pin"))
            PasswordField(_pin, "").MinHeight(56).FontSize(24).OnKey(Keys.Enter, EnterCommand).Disabled(_who is null);
        Typing = _pin;
        Keypad(decimals: false, height: 56);
        Button(Busy ? "Signing in…" : "Sign in", EnterCommand, ButtonKind.Primary)
            .FillWidth()
            .MinHeight(56)
            .Disabled(Busy || _who is null || _pin.Length == 0);
        if (_who is null && _staff is { Count: > 0 })
            Text("Choose your name first.").Small().Muted();
    }

    private static string RoleOf(string name) =>
        name.Length == 0 ? "" : char.ToUpperInvariant(name[0]) + name[1..].Replace('-', ' ');

    [Command]
    private void Again() => Open();

    [Command]
    private void Manage()
    {
        // A PIN still being checked would sign a cashier in underneath.
        if (!Busy)
            manage();
    }

    [Command]
    private void Pick(StaffMember person)
    {
        if (_who?.UserId != person.UserId)
            _pin.SetText("");
        _who = person;
        Problem = null;
        Focus("pin");
    }

    [Command]
    private async void Enter()
    {
        if (_who is not { } who || _pin.Length == 0)
            return;
        var pin = _pin.Value;
        await OnceAsync(async () => signedIn(await till.SignIn.SignInAsync(who, pin)));
        _pin.SetText("");
        if (Problem is not null)
            Focus("pin");
    }
}
