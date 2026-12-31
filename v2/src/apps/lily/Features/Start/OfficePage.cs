using Shopper.Contracts;
using Shopper.Desktop.Registers;
using Shopper.Sync;

namespace Shopper.Desktop.Features.Start;

/// <summary>
/// Signs in to run the shop, with an email and password. It has nothing to do with the till: no cashier, no shift, and
/// nothing about it is kept on this computer.
/// </summary>
/// <param name="register">The till's own register, or null on a computer that is not a till yet.</param>
public sealed partial class OfficePage(RegisterFile? register, Action<ShopClient, DeskLogin> opened, Action back) : TillPage
{
    private readonly TextEditor _server = new();
    private readonly TextEditor _shop = new() { MaxLength = 80 };
    private readonly TextEditor _email = new() { MaxLength = 254 };
    private readonly TextEditor _password = new() { KeepsUndo = false };
    private string? _serverProblem;
    private string? _emailProblem;
    private string? _passwordProblem;
    private bool _left;

    public void Open() => Focus(register is null ? "office-server" : "office-email");

    protected override void Render()
    {
        Shortcut(Keys.Escape, LeaveCommand);
        using (Content("Manage the shop").Pad(24).ItemsCenter().ScrollY())
        using (Column().Width(420).Gap(18).Margin(new Edges(Top: ByWidth(1200, 8, 40))))
        {
            using (Column().Gap(6))
            {
                Text("Manage the shop").Title().Bold();
                Text("Use your back office email and password. This does not open a till or a shift.").Muted().Wrap();
            }
            ProblemBanner();
            if (register is null)
                using (Field("Shop’s address", _serverProblem, "As shown in the back office", id: "office-server"))
                    Entry(_server, "office-server", "https://shop.local").OnKey(Keys.Enter, EnterCommand);
            using (Field("Email", _emailProblem, id: "office-email"))
                Entry(_email, "office-email").OnKey(Keys.Enter, EnterCommand);
            using (Field("Password", _passwordProblem, id: "office-password"))
                PasswordField(_password, "").FillWidth().MinHeight(48).FontSize(18).OnKey(Keys.Enter, EnterCommand);
            using (Field("Shop code", hint: "Only for a shop hosted online", id: "office-shop"))
                Entry(_shop, "office-shop").OnKey(Keys.Enter, EnterCommand);
            using (Row().Gap(12))
            {
                Button("Back", LeaveCommand).MinHeight(52).Tooltip("Esc");
                Button(Busy ? "Signing in…" : "Sign in", EnterCommand, ButtonKind.Primary).Grow().MinHeight(52).Disabled(Busy);
            }
        }
    }

    [Command]
    private async void Enter()
    {
        var address = register?.Server ?? ServerTrust.Address(_server.Value);
        _serverProblem = address is null ? "Type the address as shown, starting with https://" : null;
        _emailProblem = _email.Value.Contains('@') ? null : "Type your email address.";
        _passwordProblem = _password.Length > 0 ? null : "Type your password.";
        if (address is null || _emailProblem is not null || _passwordProblem is not null)
        {
            Focus(
                address is null ? "office-server"
                : _emailProblem is not null ? "office-email"
                : "office-password"
            );
            return;
        }
        if (!await OnceAsync(() => SignInAsync(address)))
            Focus("office-password");
    }

    private async Task SignInAsync(Uri address)
    {
        // Only setting up a till pins a box: its code proves the box is the shop's own. A password must not go to a server
        // that nothing has vouched for. The till's own identity stays out, so the two sign-ins are never mixed up.
        var client = new ShopClient(address, new ServerTrust(register?.ServerCertificate));
        DeskLogin who;
        try
        {
            who = await client.ManageAsync(_email.Value.Trim(), _password.Value, _shop.Value.Trim());
        }
        catch (Exception failed)
        {
            client.Dispose();
            if (
                register is null
                && failed.InnerException is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }
            )
                throw new ServerUnreachable(
                    "This computer does not trust that server, so your password was not sent. If it is the box in your shop, go back and set up this till first.",
                    failed,
                    sent: false
                );
            throw;
        }
        _password.SetText("");
        if (_left)
            client.Dispose();
        else
            opened(client, who);
    }

    [Command]
    private void Leave()
    {
        _left = true;
        back();
    }
}
