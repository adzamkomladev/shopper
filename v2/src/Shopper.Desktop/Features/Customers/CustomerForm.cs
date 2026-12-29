using Shopper.Desktop.Customers;
using Shopper.Desktop.Selling;
using Shopper.Domain.Customers;

namespace Shopper.Desktop.Features.Customers;

/// <summary>Adds a customer, or corrects one. Saved on this till first, so it works with the server away.</summary>
public sealed partial class CustomerForm : TillPage
{
    private readonly Till _till;
    private readonly Cashier _cashier;
    private readonly LocalCustomer? _editing;
    private readonly Action<LocalCustomer> _saved;
    private readonly Action _closed;
    private readonly TextEditor _name = new() { MaxLength = 200 };
    private readonly TextEditor _phone = new() { MaxLength = 20 };
    private readonly TextEditor _business = new() { MaxLength = 200 };
    private readonly TextEditor _tin = new() { MaxLength = 20 };
    private bool _isBusiness;
    private readonly bool _invoice;

    /// <param name="typed">What was being looked for: a phone number goes in one box, a name in the other.</param>
    public CustomerForm(
        Till till,
        Cashier cashier,
        LocalCustomer? editing,
        string typed,
        Action<LocalCustomer> saved,
        Action closed,
        bool invoice = false
    )
    {
        (_till, _cashier, _editing, _saved, _closed) = (till, cashier, editing, saved, closed);
        _invoice = invoice;
        _isBusiness = invoice;
        if (editing?.Fields is { } fields)
        {
            _name.SetText(fields.Name);
            _phone.SetText(fields.Phone);
            _business.SetText(fields.BusinessName ?? "");
            _tin.SetText(fields.Tin ?? "");
            _isBusiness = fields.Kind == CustomerKinds.Business;
        }
        else
            (typed.Any(char.IsLetter) ? _name : _phone).SetText(typed);
    }

    /// <summary>Where typing starts: at the top of what is known already, or at the first box still empty.</summary>
    public string First =>
        _invoice && _editing is not null ? "their-tin"
        : _editing is not null ? (_isBusiness ? "their-business" : "their-name")
        : _invoice ? "their-business"
        : _name.Length == 0 ? "their-name"
        : "their-phone";

    protected override void Render()
    {
        Typing = FocusIsIn("their-phone") ? _phone : null;
        using (Dialog().Width(480).Pad(24).Gap(16).OnDismiss(CloseCommand))
        {
            DialogTitle(
                _invoice ? "Invoice details"
                : _editing is null ? "Add a customer"
                : "Change the customer’s details"
            );
            using (Segmented(label: "Kind of customer").FillWidth().Fill(Colors.Background).Border(1, Colors.Border))
            {
                Outlined(Segment("Person", !_isBusiness, KindCommand(false)), !_isBusiness);
                Outlined(Segment("Business", _isBusiness, KindCommand(true)), _isBusiness);
            }
            if (_isBusiness)
                Box("Business name", _business, "their-business", "business name");
            Box(_isBusiness ? "Contact person" : "Name", _name, "their-name", "customer's name");
            Box("Phone", _phone, "their-phone", "phone", "For example 024 123 4567");
            Box("TIN or Ghana Card number", _tin, "their-tin", "TIN", "Needed for a VAT invoice in their name");
            if (Problem is not null && !Placed)
                ProblemBanner();
            using (Row().Gap(8))
            {
                Button("Cancel", CloseCommand).MinHeight(48);
                Spacer();
                Button(_editing is null ? "Add customer" : "Save changes", SaveCommand, ButtonKind.Primary)
                    .MinHeight(48)
                    .Disabled(Busy);
            }
        }
    }

    private static readonly string[] Subjects = ["business name", "customer's name", "phone", "TIN"];
    private static readonly string[] Boxes = ["their-business", "their-name", "their-phone", "their-tin"];

    private bool Placed => Subjects.Any(s => Problem!.Contains(s, StringComparison.Ordinal));

    /// <summary>A box, with the refusal beside it when it is the one the refusal speaks of.</summary>
    private void Box(string label, TextEditor editor, string id, string subject, string? hint = null)
    {
        var problem = Problem?.Contains(subject, StringComparison.Ordinal) == true ? Problem : null;
        using (Field(label, problem, hint, id: id))
            Entry(editor, id).OnKey(Keys.Enter, SaveCommand);
    }

    [Command]
    private void Kind(bool business)
    {
        _isBusiness = business;
        Focus(business ? "their-business" : "their-name");
    }

    [Command]
    private async void Save()
    {
        if (_invoice && string.IsNullOrWhiteSpace(_tin.Value))
        {
            Problem = "Enter a TIN for the invoice.";
            Focus("their-tin");
            return;
        }
        var fields = new CustomerFields(
            _name.Value,
            _phone.Value,
            _isBusiness ? CustomerKinds.Business : CustomerKinds.Individual,
            _isBusiness ? _business.Value : null,
            _tin.Value
        );
        LocalCustomer? kept = null;
        await OnceAsync(async () =>
            kept = _editing is { } old
                ? await _till.Customers.EditAsync(_cashier, old, fields)
                : await _till.Customers.CreateAsync(_cashier, fields)
        );
        if (kept is not null)
        {
            _till.Nudge();
            _saved(kept);
            return;
        }
        var wrong = Subjects.ToList().FindIndex(s => Problem?.Contains(s, StringComparison.Ordinal) == true);
        if (wrong >= 0)
            Focus(Boxes[wrong]);
    }

    [Command]
    private void Close() => _closed();
}
