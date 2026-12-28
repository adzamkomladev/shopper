using Shopper.Contracts;
using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Selling;

/// <summary>What has been paid so far, and MoMo payments that are still being approved or belong to no sale yet.</summary>
public sealed partial class CounterPage
{
    private readonly TextEditor _code = new() { MaxLength = 10, Filter = TextFilter.Number };
    private IReadOnlyList<FreePayment> _free = [];

    private void Taken()
    {
        foreach (var payment in _basket.Payments)
            using (Column(id: payment.Tender.Id).Pad(12).PadY(6).Gap(8).Fill(Colors.Well).Radius(8))
            {
                using (Row().MinHeight(44).Gap(8).ItemsCenter())
                {
                    using (Column().Grow().MinWidth(0))
                    {
                        Text(payment.Phone is { } phone ? Format($"MoMo, {phone[^4..]}") : Look.PaidBy(payment.Tender.Kind))
                            .Ellipsis();
                        State(payment);
                    }
                    Text(Money.ToDecimal(payment.Tender.Amount)).Bold().Muted(!payment.Counts);
                    if (payment.Status != MomoStatus.Confirmed || _basket.Overpaid > 0)
                        Button(
                                Icons.Close,
                                GiveBackCommand(payment.Tender),
                                ButtonKind.Ghost,
                                label: $"Take off {Look.PaidBy(payment.Tender.Kind)} {Money.ToDecimal(payment.Tender.Amount)}"
                            )
                            .Size(44)
                            .Tooltip("Take off");
                }
                if (payment.Status == MomoStatus.Code)
                    CodeBox(payment.Tender.Reference!);
            }
        if (!Settled)
            foreach (var late in _free)
                Unused(late);
    }

    private void State(BasketPayment payment)
    {
        if (payment.Tender.Kind != TenderKinds.Momo)
            return;
        if (!payment.Counts)
            Text(
                    payment.Status == MomoStatus.Expired
                        ? "They did not answer in time"
                        : payment.Problem ?? "It did not go through"
                )
                .Small()
                .TextColor(Colors.Error)
                .Wrap();
        else if (payment.Status == MomoStatus.Confirmed)
            Text("Approved").Small().TextColor(Colors.Success);
        else
            Text(payment.Status == MomoStatus.Code ? "They were sent a code" : "Waiting for their approval").Small().Muted();
    }

    /// <summary>Some networks send the payer a code to read out, before asking for their PIN.</summary>
    private void CodeBox(string reference)
    {
        using (Row().Gap(8).ItemsEnd())
        {
            using (Field("Code from their phone", _codeProblem, id: "code").Grow())
                Entry(_code, "code").OnKey(Keys.Enter, SendCodeCommand(reference));
            Button("Send code", SendCodeCommand(reference), ButtonKind.Primary).MinHeight(48).Disabled(Busy);
        }
    }

    private string? _codeProblem;

    /// <summary>Money that arrived after its sale had moved on. It is the customer's, so it is offered, never forgotten.</summary>
    private void Unused(FreePayment late)
    {
        using (Column(id: late.Reference).Pad(12).Gap(8).Fill(Colors.Tint(Colors.Accent)).Radius(8))
        {
            var came = late.Status == MomoStatus.Confirmed ? "came in" : "is still waiting for their approval";
            Text($"MoMo of {Money.ToDecimal(late.Amount)} from {late.Phone[^4..]} {came}, and is on no sale.").Wrap();
            var left = _basket.Due(TenderKinds.Momo).Balance;
            if (_basket.Quote.Sellable && Settlement.Meant(late.Amount, left) <= left)
                Button("Use it for this sale", UseCommand(late)).FillWidth().MinHeight(44);
        }
    }

    [Command]
    private async void SendCode(string reference)
    {
        _codeProblem = _code.Length < 4 ? "Type the digits they were sent." : null;
        if (_codeProblem is null)
        {
            if (await OnceAsync(() => till.Counter.SendMomoCodeAsync(cashier, reference, _code.Value)))
                _code.SetText("");
            else
                (_codeProblem, Problem) = (Problem, null);
            await ReadAsync();
            await FinishPaidAsync();
        }
        if (_finished is null && _codeProblem is not null)
            GoOn("code");
    }

    /// <summary>For a cashier who would rather ask than wait for the signal.</summary>
    [Command]
    private async void Check()
    {
        if (await OnceAsync(async () => Show(await till.Counter.CheckMomoAsync(cashier))))
            await FinishPaidAsync();
    }

    [Command]
    private async void Use(FreePayment late)
    {
        await ChangeAsync(() => till.Counter.UseMomoAsync(cashier, _basket, late.Reference));
        _free = await till.Counter.FreeMomoAsync(cashier);
        await FinishPaidAsync();
        Invalidate();
    }

    [Command]
    private async void GiveBack(SaleTender tender)
    {
        await ChangeAsync(() => till.Counter.RemoveTenderAsync(cashier, tender.Id));
        if (_basket.Customer is not null)
            LearnAccount();
        GoOn(MoneyBox);
    }
}
