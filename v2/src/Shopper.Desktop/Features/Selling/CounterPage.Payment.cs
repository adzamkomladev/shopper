using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Selling;

/// <summary>The total, how it is paid, and one button. An empty amount means the customer gave exactly what was asked.</summary>
public sealed partial class CounterPage
{
    /// <summary>No customer hands over ten million cedis: this many digits in the cash box is a barcode.</summary>
    private const int BarcodeLength = 8;

    private readonly TextEditor _amount = new() { MaxLength = 20 };
    private readonly TextEditor _approval = new() { MaxLength = 12 };
    private readonly TextEditor _last4 = new() { MaxLength = 4, Filter = TextFilter.Number };
    private string _method = TenderKinds.Cash;
    private string? _paymentProblem;

    private bool Cash => _method == TenderKinds.Cash;
    private long Due => _basket.Due(_method).Balance;

    private void Payment()
    {
        Typing = _amount;
        var due = Due;
        var given = Money.TryParse(_amount.Value, out var typed) ? typed : due;
        using (Column().Grow().Pad(20).Gap(14))
        {
            using (Column().Gap(0))
            {
                var rounded = Cash && due != _basket.Due(TenderKinds.Card).Balance;
                Text(
                        _basket.Tenders.Count > 0 ? "Still to pay"
                        : rounded ? "To pay in cash, rounded"
                        : "To pay"
                    )
                    .Muted();
                Amount(due, 46, "To pay");
                if (_basket.Quote.Totals.Levies > 0)
                    Text($"Includes {Money.ToDecimal(_basket.Quote.Totals.Levies)} VAT and levies").Small().Muted();
                else if (due > 0)
                    Text("No VAT or levies").Small().Muted();
            }
            Taken();
            using (Segmented(label: "Payment method").FillWidth().Fill(Colors.Background).Border(1, Colors.Border))
            {
                Segment("Cash", Cash, MethodCommand(TenderKinds.Cash)).Share().MinHeight(44).Center().Tooltip("Alt+1");
                Segment("Card", !Cash, MethodCommand(TenderKinds.Card)).Share().MinHeight(44).Center().Tooltip("Alt+3");
            }
            if (Cash)
                CashFields(due);
            else
                CardFields(due);
            Spacer();
            var change = given - due;
            if (Cash && _amount.Length > 0 && Lines.Count > 0)
                using (Row().ItemsBaseline())
                {
                    Text(change < 0 ? "Left to pay" : "Change").Muted().Grow();
                    Text(Money.ToDecimal(Math.Abs(change))).FontSize(22).Bold();
                }
            Button(
                    Busy ? "Saving the sale…"
                        : given < due ? Format($"Take {Money.ToDecimal(given)}")
                        : Format($"Charge {Money.ToDecimal(due)}"),
                    ChargeCommand,
                    ButtonKind.Primary
                )
                .FillWidth()
                .MinHeight(60)
                .FontSize(18)
                .Tooltip("F5")
                .Disabled(Busy || !_basket.Quote.Sellable);
        }
    }

    /// <summary>What has been paid already, each with a way to give it back.</summary>
    private void Taken()
    {
        foreach (var tender in _basket.Tenders)
            using (Row(id: tender.Id).MinHeight(44).PadStart(12).ItemsCenter().Fill(Colors.Well).Radius(8))
            {
                Text(tender.Kind == TenderKinds.Cash ? "Cash taken" : "Card taken").Grow();
                Text(Money.ToDecimal(tender.Amount)).Bold();
                Button(
                        Icons.Close,
                        GiveBackCommand(tender),
                        ButtonKind.Ghost,
                        label: $"Give back {Money.ToDecimal(tender.Amount)}"
                    )
                    .Size(44)
                    .Tooltip("Give back");
            }
    }

    private void CashFields(long due)
    {
        using (Field("Cash received, GH₵", _paymentProblem, id: "amount"))
            TextField(_amount, Look.Typed(due)).MinHeight(52).FontSize(22).OnKey(Keys.Enter, ChargeCommand);
        using (Row().Gap(8).WrapItems())
            foreach (var choice in LikelyCash.For(due))
                Button(choice == due ? "Exact" : Money.ToDecimal(choice), GiveCommand(choice), id: choice)
                    .Grow()
                    .PadX(8)
                    .MinHeight(44)
                    .Focusable(false);
        Keypad(decimals: true, height: 46);
    }

    private void CardFields(long due)
    {
        using (Field("Amount on the card, GH₵", id: "amount"))
            TextField(_amount, Look.Typed(due)).MinHeight(48).FontSize(18).OnKey(Keys.Enter, ChargeCommand);
        using (Row().Gap(12).ItemsStart())
        {
            using (Field("Approval code", _paymentProblem, "From the terminal’s slip", id: "approval").Share())
                TextField(_approval).MinHeight(48).FontSize(18).OnKey(Keys.Enter, ChargeCommand);
            using (Field("Last four", id: "last4").Width(110))
                TextField(_last4, "0000").MinHeight(48).FontSize(18).OnKey(Keys.Enter, ChargeCommand);
        }
    }

    [Command]
    private void Method(string kind)
    {
        _method = kind;
        _paymentProblem = null;
        Focus(Cash ? "amount" : "approval");
    }

    [Command]
    private void Give(long amount)
    {
        _amount.SetText(Look.Typed(amount));
        Focus("amount");
    }

    [Command]
    private async void GiveBack(SaleTender tender) => await ChangeAsync(() => till.Counter.RemoveTenderAsync(cashier, tender.Id));
}
