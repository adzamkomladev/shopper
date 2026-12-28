using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Selling;

/// <summary>Taking the money: checked here, then saved on this till before anything is said to be done.</summary>
public sealed partial class CounterPage
{
    /// <summary>F5 goes to the money first; only pressed there does it take it. One stray key must not finish a sale.</summary>
    [Command]
    private void Pay()
    {
        if (FocusIsIn("payment"))
            Charge();
        else if (_finished is null && _basket.Quote.Sellable)
            Focus(Cash ? "amount" : "approval");
    }

    [Command]
    private async void Charge()
    {
        if (_finished is not null || !_basket.Quote.Sellable)
            return;
        if (_amount.Value is { Length: >= BarcodeLength } scanned && scanned.All(char.IsAsciiDigit))
        {
            _amount.SetText("");
            await ChangeAsync(() => till.Counter.ScanAsync(cashier, scanned));
            return;
        }
        if (Tender() is not { } tender)
            return;
        var revision = _basket.Revision;
        var taken = await OnceAsync(async () =>
        {
            var paid = await till.Counter.PayAsync(cashier, revision, tender);
            Show(paid.Basket);
            _finished = paid.Receipt;
            _last = paid.Receipt ?? _last;
        });
        if (!taken)
        {
            await ShowWhyAsync();
            return;
        }
        ClearPayment();
        till.Nudge();
        Focus(_finished is null ? "amount" : "next");
    }

    /// <summary>What the boxes say, or null with the reason shown beside the box that is wrong.</summary>
    private SaleTender? Tender()
    {
        var due = Due;
        _paymentProblem = null;
        var typed = due;
        if (_amount.Length > 0 && (!Money.TryParse(_amount.Value, out typed) || typed <= 0 || typed % Money.Pesewa != 0))
            return Refuse("Type the amount, for example 50 or 45.50.", "amount");
        var amount = Settlement.Meant(typed, due);
        if (Cash)
            return new SaleTender(Guid.CreateVersion7(), TenderKinds.Cash, amount);
        if (amount > due)
            return Refuse("A card cannot take more than what is left to pay.", "amount");
        if (_approval.Length < 4 || !_approval.Value.All(char.IsAsciiLetterOrDigit))
            return Refuse("Type the code on the terminal’s slip.", "approval");
        if (_last4.Length is not (0 or 4))
            return Refuse("Type all four digits of the card, or none.", "last4");
        return new SaleTender(
            Guid.CreateVersion7(),
            TenderKinds.Card,
            amount,
            ApprovalCode: _approval.Value.ToUpperInvariant(),
            Last4: _last4.Length == 0 ? null : _last4.Value
        );
    }

    private SaleTender? Refuse(string why, string where)
    {
        _paymentProblem = why;
        Focus(where);
        return null;
    }

    /// <summary>The basket may have moved on since it was drawn. Show it as it is, and keep the reason on screen.</summary>
    private async Task ShowWhyAsync()
    {
        var why = Problem;
        await ChangeAsync(() => till.Counter.ReadAsync(cashier));
        Problem = why;
    }

    private void ClearPayment()
    {
        _amount.SetText("");
        _approval.SetText("");
        _last4.SetText("");
        _method = TenderKinds.Cash;
        _paymentProblem = null;
    }
}
