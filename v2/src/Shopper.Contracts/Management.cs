namespace Shopper.Contracts;

public sealed record DeskOption(string Value, string Label);

public sealed record DeskField(
    string Key,
    string Label,
    string Value = "",
    string Kind = "text",
    DeskOption[]? Options = null,
    bool Required = true
);

public sealed record DeskAction(string Key, string Label, DeskField[] Fields, bool Confirm = false);

public sealed record DeskRow(string Id, string Title, string Detail, string Amount, string Version, DeskAction[] Actions);

public sealed record DeskView(
    DeskOption[] Sections,
    string Section,
    string Search,
    string Day,
    string Description,
    DeskAction[] Actions,
    List<DeskRow> Rows,
    bool More,
    bool Licence = false,
    int Days = 30
);

public sealed record DeskEdit(
    string Section,
    string Action,
    Guid RequestId,
    string Id,
    string Version,
    Dictionary<string, string> Values
);

public sealed record DeskResult(string Message, string? Url = null, string? Preview = null);

public sealed record DeskLogin(string Name, string Token);

public sealed record DeskCredentials(string Email, string Password, string ShopCode);

public sealed record KybUpload(int Size, string Sha256)
{
    public const int Limit = 5 * 1024 * 1024;
}

public sealed record KybGrant(Guid Id, string Url);
