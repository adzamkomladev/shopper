using Shopper.Contracts;

namespace Shopper.Desktop.Features.Management;

/// <summary>Starting a task, and what is said once it is done.</summary>
public sealed partial class ManagementPage
{
    private DeskForm? _form;
    private DeskResult? _done;
    private bool _payable;

    /// <summary>A form that leaving would lose.</summary>
    public bool Unsaved => _form?.Unsaved == true;

    [Command]
    private void Start(DeskAction action) => Begin(null, action);

    [Command]
    private void Change(DeskRow row, int action) => Begin(row, row.Actions[action]);

    private void Begin(DeskRow? row, DeskAction action)
    {
        _done = null;
        _form = new DeskForm(client, proof, _section, row, action, ReloadAsync, Saved, Closed);
        Focus(_form.First);
    }

    /// <summary>Reads the list again, and finds the record a form is open on.</summary>
    private async Task<DeskRow?> ReloadAsync(string id)
    {
        await LoadAsync();
        return id.Length == 0 ? null : _view?.Rows.FirstOrDefault(r => r.Id == id);
    }

    private void Saved(DeskResult result)
    {
        (_form, _done, _payable) = (null, result, Payable(result.Url));
        changed();
        Load();
        Focus(SearchBox);
    }

    private void Closed()
    {
        _form = null;
        Focus(SearchBox);
        Invalidate();
    }

    /// <summary>What went wrong or what was just done. It stays until the next task: some answers hold a code to copy down.</summary>
    private void Notices()
    {
        if (Problem is null && _done is null)
            return;
        using (Column().Pad(20).Gap(12).KeepSize())
        {
            if (Problem is not null)
            {
                ProblemBanner();
                Button("Try again", RefreshCommand).MinHeight(48).Tooltip("F5");
            }
            if (_done is not { } done)
                return;
            Banner(NoticeKind.Success, done.Message, DismissCommand, id: "done");
            if (done.Url is not { Length: > 0 } link)
                return;
            using (Row().Gap(12).ItemsCenter())
            {
                Text(link).Ellipsis().Grow().MinWidth(0).Tooltip(link);
                Button("Copy link", CopyCommand).MinHeight(48);
                if (_payable)
                    Button("Open payment page", VisitCommand, ButtonKind.Primary).MinHeight(48);
            }
        }
    }

    [Command]
    private void Dismiss() => _done = null;

    [Command]
    private void Copy() => SetClipboard(_done?.Url ?? "");

    [Command]
    private void Visit()
    {
        if (_payable && _done?.Url is { } link)
            OpenUrl(link);
    }

    /// <summary>The same test the server makes: only the payment provider's own page is opened from here.</summary>
    private static bool Payable(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var url)
        && url.Scheme == "https"
        && url.IsDefaultPort
        && url.Host == "checkout.paystack.com"
        && url.UserInfo.Length == 0
        && url.AbsolutePath.Length > 1;
}
