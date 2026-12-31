using System.Globalization;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Selling;

/// <summary>The total, how it is paid, and one button. An empty amount means the customer gave exactly what was asked.</summary>
public sealed partial class CounterPage
{
    private string _method = TenderKinds.Cash;
    private (string Where, string Why)? _paymentProblem;

    private bool Cash => _method == TenderKinds.Cash;
    private long Left => _basket.Due(TenderKinds.Card).Balance;

    /// <summary>The most the chosen way of paying can take now.</summary>
    private long Due =>
        _method switch
        {
            TenderKinds.Credit => Math.Min(Left, _account?.Available ?? 0),
            TenderKinds.Loyalty => Loyalty.Worth(UsablePoints, _account?.PointValue ?? 0),
            _ => _basket.Due(_method).Balance,
        };

    private int UsablePoints => _account is { LoyaltyEnabled: true } a ? Loyalty.Usable(a.Points, a.PointValue, Left) : 0;

    private bool Settled => Lines.Count > 0 && _basket.Tenders.Count > 0 && Left == 0;

    private sealed record Way(string Kind, string Name, int Key, string Keys);

    /// <summary>The ways this sale can be paid. Account and points show only when the customer has some.</summary>
    private IEnumerable<Way> Ways()
    {
        yield return new Way(TenderKinds.Cash, "Cash", Keys.D1, "Alt+1");
        if (cashier.May(Permissions.TakeMomo))
            yield return new Way(TenderKinds.Momo, "MoMo", Keys.D2, "Alt+2");
        yield return new Way(TenderKinds.Card, "Card", Keys.D3, "Alt+3");
        if (_account is { Available: > 0 } && !Used(TenderKinds.Credit))
            yield return new Way(TenderKinds.Credit, "Account", Keys.D5, "Alt+5");
        if (UsablePoints > 0 && !Used(TenderKinds.Loyalty))
            yield return new Way(TenderKinds.Loyalty, "Points", Keys.D6, "Alt+6");
    }

    private bool Used(string kind) => _basket.Payments.Any(p => p.Tender.Kind == kind);

    private void Payment()
    {
        Typing = TypedInto();
        // The figure, the keypad and the button stay put. Only what comes between them scrolls.
        using (Column().Pad(20).PadBottom(6).KeepSize())
            ToPay();
        using (Column().Grow().MinHeight(0).ScrollY().PadX(20).PadY(6).Gap(12))
        {
            if (_basket.Overpaid is > 0 and var over)
                Banner(
                    NoticeKind.Warning,
                    $"{Money.ToDecimal(over)} more is paid than this now costs. Take a payment off, or add goods."
                );
            if (!Settled && Lines.Count > 0)
                Choosing();
            Taken();
            if (Settled && _basket.Waiting)
                Waiting();
        }
        if (Lines.Count > 0 && (!_basket.Waiting || !Settled))
            using (Column().Pad(20).PadTop(8).Gap(10).KeepSize())
            {
                if (!Settled && _method != TenderKinds.Card)
                    Keypad(decimals: _method != TenderKinds.Loyalty, height: 44);
                Taking();
            }
    }

    private void ToPay()
    {
        var rounded = Cash && Due != Left;
        using (Column().Gap(0))
        {
            Text(
                    Settled
                        ? _basket.Overpaid > 0
                            ? "Now costs"
                            : _basket.Waiting
                                ? "Awaiting MoMo approval"
                                : "Paid in full"
                        : _basket.Tenders.Count > 0
                            ? (rounded ? "Still to pay in cash, rounded" : "Still to pay")
                            : rounded
                                ? "To pay in cash, rounded"
                                : "To pay"
                )
                .Muted();
            Amount(
                _basket.Overpaid > 0 ? _basket.Quote.Totals.Gross
                    : Settled && _basket.Waiting ? _basket.Awaited
                    : Settled ? _basket.Due(TenderKinds.Card).Total
                    : Cash ? Due
                    : Left,
                46,
                "To pay"
            );
            if (!Settled && _basket.Waiting)
                Text($"Awaiting MoMo approval for {Money.ToDecimal(_basket.Awaited)}").Small().Muted();
            if (_basket.Tenders.Count > 0)
                return;
            if (_basket.Quote.Totals.Levies > 0)
                Text($"Includes {Money.ToDecimal(_basket.Quote.Totals.Levies)} VAT and levies").Small().Muted();
            else if (Lines.Count > 0)
                Text("No VAT or levies").Small().Muted();
        }
    }

    private void Waiting()
    {
        Text("The sale finishes by itself when they approve.").Muted().Wrap();
        Button("Check now", CheckCommand, id: "check").FillWidth().MinHeight(48).Disabled(Busy);
    }

    private void Choosing()
    {
        using (Segmented(label: "Payment method").FillWidth().Fill(Colors.Background).Border(1, Colors.Border))
            foreach (var way in Ways())
                Outlined(Segment(way.Name, way.Kind == _method, MethodCommand(way.Kind), id: way.Kind), way.Kind == _method)
                    .PadX(0)
                    .Tooltip(way.Keys);
        Fields(Due);
    }

    private void Taking()
    {
        var due = Due;
        var given = Settled ? Left : Given(due);
        var target = Cash ? due : Left;
        if (Lines.Count > 0 && given is { } offered && (offered < target || (Cash && _amount.Length > 0)))
            using (Row().ItemsBaseline())
            {
                Text(offered < target ? "Left to pay after this" : "Change").Muted().Grow();
                Text(Money.ToDecimal(Math.Abs(offered - target))).FontSize(22).Bold();
            }
        Button(
                Busy ? Doing
                    : Settled ? "Finish the sale"
                    : Verb(given ?? due, target),
                ChargeCommand,
                ButtonKind.Primary,
                id: "charge"
            )
            .FillWidth()
            .MinHeight(60)
            .FontSize(18)
            .Tooltip("F5")
            .Disabled(Busy || !_basket.Quote.Sellable || _basket.Overpaid > 0);
    }

    private string Doing => _method == TenderKinds.Momo ? "Asking…" : "Saving the sale…";

    private string Verb(long given, long target)
    {
        var sum = Money.ToDecimal(Cash && given > target ? target : given);
        return _method == TenderKinds.Momo ? $"Request {sum}{Whose}"
            : _method == TenderKinds.Credit ? $"Put {sum} on account"
            : given < target ? $"Take {sum}"
            : $"Charge {sum}";
    }

    /// <summary>What the boxes come to, or null while that is not an amount.</summary>
    private long? Given(long due)
    {
        if (_method == TenderKinds.Loyalty)
            return _points.Length == 0 ? due
                : int.TryParse(_points.Value, out var points) ? Loyalty.Worth(points, _account!.PointValue)
                : null;
        return _amount.Length == 0 ? due
            : Money.TryParse(_amount.Value, out var typed) ? typed
            : null;
    }

    [Command]
    private void Method(string kind)
    {
        if (_finished is not null || Settled)
            return;
        _method = kind;
        _paymentProblem = null;
        if (kind == TenderKinds.Momo && _phone.Length == 0)
            _phone.SetText(_basket.Customer?.Fields.Phone ?? "");
        if (kind == TenderKinds.Loyalty)
            _points.SetText("");
        Focus(MoneyBox);
    }

    [Command]
    private void Give(long amount)
    {
        _amount.SetText(Look.Typed(amount));
        Focus("amount");
    }
}
