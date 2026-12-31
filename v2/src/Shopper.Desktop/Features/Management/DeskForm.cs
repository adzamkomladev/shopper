using Shopper.Contracts;
using Shopper.Sync;

namespace Shopper.Desktop.Features.Management;

/// <summary>
/// One management task: its boxes, a last look if asked, and the answer. Nothing is queued; typing stays until saved or closed.
/// </summary>
public sealed partial class DeskForm(
    ShopClient client,
    string proof,
    string section,
    DeskRow? row,
    DeskAction action,
    Func<string, Task<DeskRow?>> reload,
    Action<DeskResult> saved,
    Action closed
) : TillPage
{
    private readonly DeskInput[] _inputs = [.. action.Fields.Select(f => new DeskInput(f))];
    private DeskRow? _row = row;
    private bool _checking;

    /// <summary>A request whose answer was lost. It is sent again exactly as it was, so it can only happen once.</summary>
    private DeskEdit? _sent;

    public bool Unsaved => Busy || _sent is not null || _inputs.Any(i => i.Dirty);

    /// <summary>Where the keyboard starts. A question starts on the way out, so a stray Enter does nothing.</summary>
    public string First =>
        _inputs.Length > 0 ? _inputs[0].Id
        : action.Confirm ? "desk-form-back"
        : "desk-form-save";

    private bool Reviewing => _checking || _inputs.Length == 0;

    protected override void Render()
    {
        using (Dialog().Width(_sheet ? 760 : 540).Pad(24).Gap(16).OnDismiss(CloseCommand))
        {
            DialogTitle(Title);
            if (_row is { } about)
                Text(about.Title).Bold().Wrap();
            ProblemBanner();
            Planned();
            if (_sent is not null && !Busy)
                Text("The answer was lost, so this may already be saved. Send it again to find out. It is never done twice.")
                    .Wrap();
            // The last look and the boxes are separate lists, so neither inherits the other's scroll. The last look takes focus keys.
            if (Reviewing)
                using (
                    Column(id: "desk-review", role: Role.Region, label: "Check these details")
                        .Gap(14)
                        .PadX(4)
                        .MaxHeight(380)
                        .ScrollY()
                        .Focusable()
                        .Disabled(Busy || _sent is not null)
                )
                    Review();
            else
                using (Column(id: "desk-fields").Gap(14).PadX(4).MaxHeight(380).ScrollY().Disabled(Busy || _sent is not null))
                    foreach (var input in _inputs)
                        Draw(input);
            using (Row().Gap(12))
            {
                Button(_checking && _sent is null ? "Back" : "Cancel", BackCommand, id: "desk-form-back")
                    .MinHeight(48)
                    .Disabled(Busy);
                Spacer();
                Button(SaveLabel, SaveCommand, ButtonKind.Primary, id: "desk-form-save")
                    .MinHeight(48)
                    .Tooltip(SaveKey)
                    .Disabled(Busy);
            }
        }
    }

    private void Review()
    {
        if (action.Confirm)
            Text("Check this first. It takes effect as soon as you confirm.").Wrap();
        foreach (var input in _inputs)
            using (Row(id: input.Field.Key).Gap(12).ItemsStart())
            {
                Text(input.Field.Label).Muted().Wrap().Share();
                Text(input.Words).Bold().Wrap().Share();
            }
    }

    [Command]
    private async void Save()
    {
        if (Busy)
            return;
        if (_sent is null && !Ready())
            return;
        var checks = Checks;
        var (id, version) = (_row?.Id ?? "", _plan?.Preview ?? _row?.Version ?? "");
        var edit = _sent;
        DeskResult? done = null;
        var gone = false;
        await OnceAsync(async () =>
        {
            try
            {
                // Files go up first. A request that was already sent is sent again exactly as it was.
                edit ??= await ComposeAsync(id, version);
                done = await client.SubmitAsync(edit, proof);
            }
            // The window closed under the request. Nothing is shown: the answer, if any, was never seen.
            catch (Exception closing) when (ManagementPage.Gone(closing))
            {
                gone = true;
            }
        });
        if (gone)
            return;
        if (done is { Preview.Length: > 0 })
        {
            _plan = done;
            Focus(First);
            return;
        }
        if (done is not null)
        {
            saved(done);
            return;
        }
        _plan = null;
        _sent = Refusal switch
        {
            // A check saves nothing, so losing its answer leaves nothing in doubt.
            _ when checks => null,
            ServerUnreachable { Sent: true } => edit,
            // These say nothing about an earlier try whose answer was lost.
            ServerUnreachable or ServerRefused { Status: 401 or 403 or 429 } => _sent,
            _ => null,
        };
        if (_sent is null)
            _checking = false;
        Outdated();
        Focus(_sent is null ? First : "desk-form-save");
        var fresh = await reload(id);
        if (_sent is null && fresh is not null && fresh.Version != version)
            Renew(fresh);
        Invalidate();
    }

    /// <summary>Everything asked for is there, and a task that wants a last look has had it.</summary>
    private bool Ready()
    {
        foreach (var input in _inputs)
            input.Problem = ProblemOf(input);
        if (_inputs.FirstOrDefault(i => i.Problem is not null) is { } missing)
        {
            _checking = false;
            Focus(missing.Id);
            return false;
        }
        if (!action.Confirm || Reviewing)
            return true;
        (_checking, Problem) = (true, null);
        ScrollTo("desk-review", 0);
        Focus("desk-form-back");
        return false;
    }

    /// <summary>Carries on from the record as it is now, showing what changed beside what was typed.</summary>
    private void Renew(DeskRow fresh)
    {
        _row = fresh;
        if (fresh.Actions.FirstOrDefault(a => a.Key == action.Key) is not { } now)
            return;
        for (var at = 0; at < _inputs.Length; at++)
            if (now.Fields.FirstOrDefault(f => f.Key == _inputs[at].Field.Key) is { } field)
                _inputs[at] = _inputs[at].Renewed(field);
        Problem = "This changed while you had it open. What you typed is kept. Check it, then save again.";
    }

    [Command]
    private void Back()
    {
        if (!_checking || _sent is not null)
        {
            Close();
            return;
        }
        (_checking, Problem) = (false, null);
        ScrollTo("desk-fields", 0);
        Focus(First);
    }

    [Command]
    private void Close()
    {
        if (!Busy)
            closed();
    }
}
