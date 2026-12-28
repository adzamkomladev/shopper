using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;

namespace Shopper.Desktop.Features.Prices;

/// <summary>The chosen product: its price now, what it should become, and why.</summary>
public sealed partial class PricesPage
{
    private static readonly string[] Reasons = ["New delivery cost", "Supplier change", "Promotion", "Correction"];

    private void Panel()
    {
        using (Column().Grow().Pad(24).Gap(18))
        {
            if (_chosen is not { } product)
            {
                Text("Choose a product").Heading().Bold();
                Text("Its price shows here.").Muted();
                return;
            }
            using (Column().Gap(2))
            {
                Text(product.Name).Heading().Bold().Wrap();
                if (product.Price is { } now)
                    Amount(now, 38, "Price now");
                else
                    Text("No price yet").FontSize(28).Bold();
                Text(Look.Each(product.Unit)).Muted();
            }
            if (!cashier.May(Permissions.WriteProducts))
            {
                Text("Your role can see prices. A manager can change them.").Muted().Wrap();
                return;
            }
            if (!Online)
                Banner(
                    NoticeKind.Warning,
                    "Prices change on the shop’s server, and it cannot be reached. Selling goes on at the current prices."
                );
            ProblemBanner();
            using (
                Field(
                    "New price, GH₵",
                    _priceProblem,
                    Unlikely(product.Price) is null ? Compared(product.Price) : null,
                    id: "price"
                )
            )
                TextField(_price, "0.00").MinHeight(52).FontSize(22).OnKey(Keys.Enter, SaveCommand);
            if (Unlikely(product.Price) is { } unlikely)
                Text(unlikely).TextColor(Colors.Warning).Bold().Wrap();
            using (Field("Reason", _reasonProblem, "Kept with the change", id: "reason"))
                TextField(_reason, "New delivery cost").MinHeight(48).OnKey(Keys.Enter, SaveCommand);
            using (Row().Gap(8).WrapItems())
                foreach (var reason in Reasons)
                    Button(reason, BecauseCommand(reason), id: reason).PadX(12).MinHeight(44).Focusable(false);
            Button(
                    Busy ? "Saving…"
                        : Typed is { } to ? Format($"Change to {Money.ToDecimal(to)}")
                        : "Change the price",
                    SaveCommand,
                    ButtonKind.Primary
                )
                .FillWidth()
                .MinHeight(56)
                .Disabled(Busy || !Online);
        }
    }

    private long? Typed => Money.TryParse(_price.Value, out var next) && next is > 0 and <= PriceRules.Highest ? next : null;

    private string? Compared(long? now) =>
        now is > 0 && Typed is { } next && next != now
            ? $"{Money.ToDecimal(Math.Abs(next - now.Value))} {(next > now ? "more" : "less")} than today"
            : null;

    /// <summary>Catches the slipped digit: 68.90 typed as 689 reads "10 times" before anyone saves it.</summary>
    private string? Unlikely(long? now) =>
        now is not > 0 || Typed is not { } next ? null
        : next >= now * 3 ? $"About {Math.Round((double)next / now.Value)} times today’s price. Check the amount."
        : next * 3 <= now ? "Less than a third of today’s price. Check the amount."
        : null;

    [Command]
    private void Because(string reason)
    {
        _reason.SetText(reason);
        Focus("reason");
    }

    [Command]
    private async void Save()
    {
        if (_chosen is not { } product || !Online)
            return;
        var reason = _reason.Value.Trim();
        var read = Money.TryParse(_price.Value, out var amount) && amount % Money.Pesewa == 0;
        _priceProblem =
            !read || amount <= 0 ? "Type a price, for example 12.50."
            : amount > PriceRules.Highest ? "That is not a price. Was it a barcode?"
            : null;
        _reasonProblem = reason.Length == 0 ? "Say why, in a few words." : null;
        if (_priceProblem is not null || _reasonProblem is not null)
        {
            Focus(_priceProblem is not null ? "price" : "reason");
            return;
        }
        var change = new SetPriceRequest(amount, reason);
        if (!await OnceAsync(() => till.Client.SetPriceAsync(product.Id, change, cashier.Session.Token)))
            return;
        till.Nudge();
        _price.SetText("");
        _reason.SetText("");
        saved($"{product.Name} is now {Money.ToDecimal(amount)}");
        Focus("search");
    }
}
