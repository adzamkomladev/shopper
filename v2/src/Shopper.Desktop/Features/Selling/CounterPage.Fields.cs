using System.Globalization;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Selling;

/// <summary>What each way of paying has to be told.</summary>
public sealed partial class CounterPage
{
    /// <summary>No customer hands over ten million cedis: this many digits in the cash box is a barcode.</summary>
    private const int BarcodeLength = 8;

    private static readonly (string Network, string Name)[] Networks =
    [
        ("mtn", "MTN"),
        ("telecel", "Telecel"),
        ("airteltigo", "AT"),
    ];

    private readonly TextEditor _amount = new() { MaxLength = 20 };
    private readonly TextEditor _approval = new() { MaxLength = 12 };
    private readonly TextEditor _last4 = new() { MaxLength = 4, Filter = TextFilter.Number };
    private readonly TextEditor _phone = new() { MaxLength = 20 };
    private readonly TextEditor _points = new() { MaxLength = 9, Filter = TextFilter.Number };
    private string _network = "mtn";

    /// <summary>The last look at whose phone will ring, before it does.</summary>
    private string Whose
    {
        get
        {
            var digits = string.Concat(_phone.Value.Where(char.IsAsciiDigit));
            return digits.Length < 9 ? "" : $" · {Networks.First(n => n.Network == _network).Name} {digits[^4..]}";
        }
    }

    /// <summary>The box still missing something, where the cursor belongs.</summary>
    private string MoneyBox =>
        _basket.Payments.Any(p => p.Status == MomoStatus.Code) ? "code"
        : Settled ? (_basket.Waiting ? "check" : "charge")
        : _method == TenderKinds.Card ? "approval"
        : _method == TenderKinds.Loyalty ? "points"
        : _method == TenderKinds.Momo && _phone.Length == 0 ? "phone"
        : "amount";

    /// <summary>What the on-screen keys type into.</summary>
    private TextEditor TypedInto() =>
        FocusIsIn("phone") ? _phone
        : FocusIsIn("code") ? _code
        : _method == TenderKinds.Loyalty ? _points
        : _amount;

    private void Fields(long due)
    {
        if (_method == TenderKinds.Card)
            CardFields(due);
        else if (_method == TenderKinds.Momo)
            MomoFields(due);
        else if (_method == TenderKinds.Loyalty)
            PointsField();
        else
            MoneyField(due);
        if (_method != TenderKinds.Card)
            Keypad(decimals: _method != TenderKinds.Loyalty, height: 46);
    }

    private void MoneyField(long due)
    {
        var hint = Cash ? null : $"{Money.ToDecimal(_account?.Available ?? 0)} left to spend on account";
        using (Field(Cash ? "Cash received, GH₵" : "Put on account, GH₵", _paymentProblem, hint, id: "amount"))
            Entry(_amount, "amount", Look.Typed(due), 52).OnKey(Keys.Enter, ChargeCommand);
        if (!Cash)
            return;
        using (Row().Gap(8).WrapItems())
            foreach (var choice in LikelyCash.For(due))
                Button(choice == due ? "Exact" : Money.ToDecimal(choice), GiveCommand(choice), id: choice)
                    .Grow()
                    .PadX(8)
                    .MinHeight(44)
                    .Focusable(false);
    }

    private void PointsField()
    {
        var account = _account!;
        var hint = $"{account.Points:N0} points, {Money.ToDecimal(account.PointValue)} each";
        using (Field("Points to use", _paymentProblem, hint, id: "points"))
            Entry(_points, "points", UsablePoints.ToString(CultureInfo.InvariantCulture), 52).OnKey(Keys.Enter, ChargeCommand);
    }

    private void MomoFields(long due)
    {
        using (Segmented(label: "Network").FillWidth().Fill(Colors.Background).Border(1, Colors.Border))
            foreach (var (network, name) in Networks)
                Outlined(Segment(name, network == _network, NetworkCommand(network), id: network), network == _network);
        using (Row().Gap(12).ItemsStart())
        {
            using (Field("Their MoMo number", _paymentProblem, id: "phone").Share())
                Entry(_phone, "phone", "024 123 4567").OnKey(Keys.Enter, ChargeCommand);
            using (Field("Amount, GH₵", id: "amount").Width(124))
                Entry(_amount, "amount", Look.Typed(due)).OnKey(Keys.Enter, ChargeCommand);
        }
    }

    private void CardFields(long due)
    {
        using (Field("Amount on the card, GH₵", id: "amount"))
            Entry(_amount, "amount", Look.Typed(due)).OnKey(Keys.Enter, ChargeCommand);
        using (Row().Gap(12).ItemsStart())
        {
            using (Field("Approval code", _paymentProblem, "From the terminal’s slip", id: "approval").Share())
                Entry(_approval, "approval").OnKey(Keys.Enter, ChargeCommand);
            using (Field("Last four", id: "last4").Width(110))
                Entry(_last4, "last4", "0000").OnKey(Keys.Enter, ChargeCommand);
        }
    }

    [Command]
    private void Network(string network)
    {
        _network = network;
        Focus(MoneyBox);
    }

    private void ClearPayment()
    {
        foreach (var box in (TextEditor[])[_amount, _approval, _last4, _phone, _points, _code])
            box.SetText("");
        _method = TenderKinds.Cash;
        _paymentProblem = _codeProblem = null;
    }
}
