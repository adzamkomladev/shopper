using Shopper.Desktop.Selling;
using Shopper.Desktop.Stock;
using Shopper.Domain;
using Shopper.Domain.Stock;

namespace Shopper.Desktop.Features.Stock;

public sealed partial class StockPage
{
    /// <summary>Counted lines whose goods this till has moved since.</summary>
    private HashSet<Guid> _moved = [];

    private Dictionary<Guid, StockMark> Marks() => _count.Lines.ToDictionary(line => line.Key, line => line.Value.Since);

    /// <summary>Back from the till or from a delivery: says which lines need another count before saving is tried.</summary>
    private async void Recheck()
    {
        await TryAsync(async () => _moved = (await till.Stock.MarkAsync(Marks())).Moved);
        Invalidate();
    }

    [Command]
    private void Find()
    {
        if (Busy)
            return;
        Current.Chosen = null;
        _search.SetText("");
        Focus("stockSearch");
        Search();
    }

    [Command]
    private async void Search()
    {
        var query = _search.Value;
        await TryAsync(async () =>
        {
            var results = await till.Counter.SearchAsync(query);
            if (query == _search.Value)
                _products = results;
        });
    }

    [Command]
    private async void First()
    {
        var query = _search.Value;
        await TryAsync(async () =>
        {
            var matches = await till.Counter.SearchAsync(query);
            if (_search.Value != query)
                return;
            if (matches is [var first, ..])
                await ChooseAsync(first);
            else
                _search.SelectAll();
        });
    }

    [Command]
    private async void Choose(FoundProduct product) => await TryAsync(() => ChooseAsync(product));

    private async Task ChooseAsync(FoundProduct product)
    {
        if (Busy)
            return;
        var draft = Current;
        if (draft.Lines.Count >= StockDocument.MaxLines && !draft.Lines.ContainsKey(product.Id))
        {
            Problem = $"Save this {(Counting ? "count" : "delivery")}, then start another.";
            _search.SelectAll();
            return;
        }
        if (Counting)
        {
            var (now, moved) = await till.Stock.MarkAsync(Marks());
            if (Busy || draft != Current)
                return;
            (draft.Since, _moved) = (now, moved);
        }
        draft.Chosen = product;
        draft.Caption = $"{(Counting ? "Counted" : "Received")}, {product.Unit}";
        // A figure from before a sale is not offered again: Enter alone would pass it off as a new count.
        var stands = draft.Lines.TryGetValue(product.Id, out var line) && !(Counting && _moved.Contains(product.Id));
        draft.Amount.SetText(stands ? Quantity.Format(line.Amount) : "");
        Current.Amount.SelectAll();
        Focus("amount");
    }

    [Command]
    private void Add() => AddLine();

    private bool AddLine()
    {
        if (Busy || Current.Chosen is not { } product)
            return false;
        var valid = Quantity.TryParse(Current.Amount.Value, out var amount);
        if (!valid || (!Counting && amount == 0))
        {
            Problem = valid ? "Type how much arrived." : "Type a quantity, for example 3 or 0.75. Was that a barcode?";
            Focus("amount");
            return false;
        }
        Current.Lines[product.Id] = (product, amount, Current.Since);
        if (Counting)
            _moved.Remove(product.Id);
        Find();
        return true;
    }

    [Command]
    private void Remove(FoundProduct product)
    {
        if (!Busy)
            Current.Lines.Remove(product.Id);
    }
}
