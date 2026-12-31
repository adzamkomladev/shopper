using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Customers;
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
        else
            Tender();
    }

    [Command]
    private void Tender()
    {
        if (_finished is null && _basket.Quote.Sellable)
        {
            SetQuantity();
            Focus(MoneyBox);
        }
    }

    [Command]
    private async void Charge()
    {
        if (_finished is not null || !_basket.Quote.Sellable)
            return;
        // What is still being typed changes what is owed. It is taken first, and the new total is what the next press takes.
        if (_editing is not null)
        {
            SetQuantity();
            return;
        }
        if (Settled)
        {
            await FinishPaidAsync();
            return;
        }
        if (_amount.Value is { Length: >= BarcodeLength } scanned && scanned.All(char.IsAsciiDigit))
        {
            _amount.SetText("");
            await ChangeAsync(() => till.Counter.ScanAsync(cashier, scanned));
            return;
        }
        if (Payment(Due) is { } take)
            await TakeAsync(take);
    }

    /// <summary>Once every payment is in, nothing is left to press: the sale is saved and the receipt shows.</summary>
    private async Task FinishPaidAsync()
    {
        if (_finished is null && _editing is null && !Busy && _basket.Covered)
            await TakeAsync(() => till.Counter.PayAsync(cashier, _basket, null));
    }

    private async Task TakeAsync(Func<Task<PaymentTaken>> take)
    {
        var taken = await OnceAsync(async () =>
        {
            var paid = await take();
            Show(paid.Basket);
            _finished = paid.Receipt;
            _last = paid.Receipt ?? _last;
            Face();
        });
        if (!taken)
        {
            await ShowWhyAsync();
            return;
        }
        ClearPayment();
        till.Nudge();
        if (_finished is { } receipt)
            _ = till.Printing.AfterAsync(cashier, receipt);
        // Part of their credit or points may now be spoken for.
        if (_basket.Customer is not null)
            LearnAccount();
        GoOn(_finished is null ? MoneyBox : "next");
        await FinishPaidAsync();
    }

    /// <summary>What the boxes say, or null with the reason shown beside the box that is wrong.</summary>
    private Func<Task<PaymentTaken>>? Payment(long due)
    {
        _paymentProblem = null;
        var basket = _basket;
        if (_method == TenderKinds.Loyalty)
            return Points() is { } points
                ? () => till.Counter.PayOnAccountAsync(cashier, basket, TenderKinds.Loyalty, points: points)
                : null;
        // Money goes down to the pesewa; what weighing leaves beyond that is settled with it.
        if (
            !Money.TryParse(_amount.Length > 0 ? _amount.Value : Look.Typed(due), out var typed)
            // Rounding can leave a few pesewas in cash at nothing.
            || (typed <= 0 && !(Cash && due == 0))
            || typed % Money.Pesewa != 0
        )
            return Refuse("Type the amount, for example 50 or 45.50.", "amount");
        var meant = Settlement.Meant(typed, due);
        if (!Cash && meant > due)
            return Refuse($"No more than {Money.ToDecimal(due)} can be paid this way.", "amount");
        if (_method == TenderKinds.Credit)
            return () => till.Counter.PayOnAccountAsync(cashier, basket, TenderKinds.Credit, meant);
        if (_method == TenderKinds.Momo)
            return Momo(basket, typed);
        return Tender(meant) is { } tender ? () => till.Counter.PayAsync(cashier, basket, tender) : null;
    }

    private Func<Task<PaymentTaken>>? Momo(BasketView basket, long amount)
    {
        if (CustomerFields.NormalPhone(_phone.Value) is not { } phone)
            return Refuse("Type the number that will pay.", "phone");
        var network = _network;
        return async () => new PaymentTaken(await till.Counter.AskMomoAsync(cashier, basket, amount, phone, network), null);
    }

    private int? Points()
    {
        var typed =
            _points.Length == 0 ? UsablePoints
            : int.TryParse(_points.Value, out var points) ? points
            : 0;
        if (typed > 0 && typed <= UsablePoints)
            return typed;
        Refuse($"Type a number of points up to {UsablePoints:N0}.", "points");
        return null;
    }

    private SaleTender? Tender(long amount)
    {
        if (Cash)
            return new SaleTender(Guid.CreateVersion7(), TenderKinds.Cash, amount);
        if (_approval.Length < 4 || !_approval.Value.All(char.IsAsciiLetterOrDigit))
            Refuse("Type the code on the terminal’s slip.", "approval");
        else if (_last4.Length is not (0 or 4))
            Refuse("Type all four digits of the card, or none.", "last4");
        else
            return new SaleTender(
                Guid.CreateVersion7(),
                TenderKinds.Card,
                amount,
                ApprovalCode: _approval.Value.ToUpperInvariant(),
                Last4: _last4.Length == 0 ? null : _last4.Value
            );
        return null;
    }

    private Func<Task<PaymentTaken>>? Refuse(string why, string where)
    {
        _paymentProblem = (where, why);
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
}
