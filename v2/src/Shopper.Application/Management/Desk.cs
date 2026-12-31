using System.Globalization;
using Npgsql;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk(
    NpgsqlConnection Db,
    Guid Org,
    Guid Actor,
    string Role,
    HashSet<string> Permissions,
    Guid[] Branches,
    DeskOption[] Sections,
    bool Unrestricted,
    bool Licence,
    Shopper.Application.Verification.PublicSite Site,
    Billing.BillingCheckout Checkout,
    Payments.MomoGateways Gateways,
    bool IdentityReady,
    bool ReviewOffice
)
{
    private const int Size = 30;
    private const int Limit = Size + 1;
    private string Pattern => $"%{Search}%";
    private string Search { get; set; } = "";
    private DateOnly Day { get; set; }
    private int Offset { get; set; }
    private string? Target { get; set; }

    private bool May(string permission) => Permissions.Contains(permission);

    private bool Wide(string permission) => Unrestricted && May(permission);

    public async Task<DeskView> ViewAsync(
        string? section,
        string search,
        DateOnly day,
        int page,
        string? target,
        CancellationToken ct,
        int days = 30
    )
    {
        var key = string.IsNullOrEmpty(section) ? Sections[0].Value : section;
        if (!Sections.Any(s => s.Value == key))
            throw Denied();
        Search = search;
        Day = day;
        Offset = page * Size;
        Target = string.IsNullOrEmpty(target) ? null : target;
        var part = key switch
        {
            "catalogue" => await CatalogueAsync(ct),
            "mappings" => await MappingsAsync(ct),
            "kyc" => await IdentityAsync(ct),
            "kyb" => await BusinessAsync(ct),
            "gateways" => await GatewaysAsync(ct),
            "suppliers" => await SuppliersAsync(ct),
            "stock" => await StockAsync(ct),
            "records" => await RecordsAsync(ct),
            "movements" => await MovementsAsync(ct),
            "dead-stock" => await DeadStockAsync(days, ct),
            "valuation" => await ValuationAsync(ct),
            "takes" => await TakesAsync(ct),
            "sheet" => await SheetAsync(ct),
            "customers" => await CustomersAsync(ct),
            "orders" => await OrdersAsync(ct),
            "order-payments" => await OrderPaymentsAsync(ct),
            "reviews" => await ReviewsAsync(ct),
            "branches" => await LocationsAsync(ct),
            "settings" => await SettingsAsync(ct),
            "online" => await OnlineAsync(ct),
            "exports" => await ExportsAsync(ct),
            "staff" => await StaffAsync(ct),
            "invitations" => await InvitationsAsync(ct),
            "billing" => await BillingAsync(ct),
            "reports" => await ReportsAsync(ct),
            "finance" => await FinanceAsync(ct),
            "tax" => await TaxAsync(ct),
            "journal" => await JournalAsync(ct),
            "fiscal" => await FiscalAsync(ct),
            "audit" => await AuditAsync(ct),
            "ageing" => await AgeingAsync(ct),
            "roles" => await RolesAsync(ct),
            "devices" => await DevicesAsync(ct),
            "policies" => await PoliciesAsync(ct),
            "tiers" => await TiersAsync(ct),
            "products" => await ProductsAsync(ct),
            "statements" => await StatementsAsync(ct),
            "returns" => await ReturnsAsync(ct),
            "integrity" => await IntegrityAsync(ct),
            _ => throw Denied(),
        };
        return new DeskView(
            Sections,
            key,
            Search,
            day.ToString("yyyy-MM-dd"),
            part.Description,
            part.Actions,
            [.. part.Rows.Take(Size)],
            part.Rows.Count > Size,
            Licence,
            days
        );
    }

    public async Task<DeskAction> ValidateAsync(DeskEdit edit, CancellationToken ct)
    {
        var day =
            edit is { Section: "returns", Action: "input" } && edit.Values.TryGetValue("period", out var period)
                ? Date(period + "-01")
                : Accra.Day(DateTimeOffset.UtcNow);
        var view = await ViewAsync(edit.Section, "", day, 0, edit.Id, ct);
        var row = edit.Id == "" ? null : view.Rows.SingleOrDefault(r => r.Id == edit.Id) ?? throw Conflict();
        if ((row?.Version ?? "") != edit.Version)
            throw Conflict();
        var action = (row?.Actions ?? view.Actions).SingleOrDefault(a => a.Key == edit.Action) ?? throw Denied();
        foreach (var field in action.Fields)
        {
            var raw = edit.Values.GetValueOrDefault(field.Key, "");
            // A final tab denotes an empty cell, including the optional tax class on an existing SKU.
            var value = field.Kind == "spreadsheet" || field.Key == "password" ? raw : raw.Trim();
            if ((field.Required && value == "") || (field.Options is not null && !field.Options.Any(o => o.Value == value)))
                throw new RuleException("MALFORMED", $"Check {field.Label} and try again.");
            edit.Values[field.Key] = value;
        }
        if (edit.Values.Count != action.Fields.Length)
            throw Conflict();
        return action;
    }

    public Task ApplyAsync(CommandScope scope, DeskEdit edit, CancellationToken ct) =>
        edit.Section switch
        {
            "catalogue" => ProductAsync(scope, edit, ct),
            "mappings" => SetMappingAsync(scope, edit, ct),
            "gateways" => GatewayAsync(edit, ct),
            "customers" when edit.Action == "verify-credit" => OpenIdentityAsync(scope, edit, ct),
            "staff" when edit.Action == "verify-role" => OpenIdentityAsync(scope, edit, ct),
            "kyc" when edit.Action == "resend" => ResendAsync(scope, Guid.Parse(edit.Id), ct),
            "kyc" when edit.Action is "identify" or "skip" => IdentifyAsync(scope, edit, ct),
            "kyc" => DecideIdentityAsync(scope, edit, ct),
            "suppliers" => SupplierAsync(edit, ct),
            "stock" => MoveAsync(scope, edit, ct),
            "takes" or "sheet" => TakeAsync(scope, edit, ct),
            "customers" => CustomerAsync(scope, edit, ct),
            "orders" => FulfilAsync(scope, edit, ct),
            "reviews" => ModerateAsync(scope, edit, ct),
            "staff" => MemberAsync(scope, edit, ct),
            "invitations" => CancelInvitationAsync(scope, edit, ct),
            "branches" => LocationAsync(edit, ct),
            "settings" => StoreAsync(scope, edit, ct),
            "online" => OnlineSettingsAsync(edit, ct),
            "exports" => ExportAsync(scope, edit, ct),
            "policies" => PolicyAsync(scope, edit, ct),
            "tiers" => TierAsync(edit, ct),
            "returns" => ReturnAsync(edit, ct),
            "devices" => RevokeAsync(edit, ct),
            "roles" => RoleAsync(edit, ct),
            "finance" => BooksAsync(scope, edit, ct),
            "tax" => RuleAsync(scope, edit, ct),
            _ => throw Denied(),
        };

    private sealed record Section(string Description, DeskAction[] Actions, List<DeskRow> Rows);

    public static RuleException Denied() => new("FORBIDDEN", "You do not have permission for this task.");

    public static RuleException Conflict() =>
        new("CONFLICT", "This record has changed. Refresh and review it before saving again.");

    public static DateOnly Date(string text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
        && date.Year is >= 1900 and < 9999
            ? date
            : throw new RuleException("MALFORMED", "Enter a valid date.");

    private static long Amount(string text) =>
        Money.TryParse(text, out var amount)
            ? amount
            : throw new RuleException("MALFORMED", "Enter a valid non-negative amount, for example 12.50.");

    private static DeskField Choice(string field, string label, DeskOption[] options, string? value = null) =>
        new(field, label, value ?? options[0].Value, "choice", options);

    private static DeskRow Info(string title, string detail, string amount = "") => new(title, title, detail, amount, "", []);
}
