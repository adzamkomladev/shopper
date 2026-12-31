using System.Text.Json.Nodes;
using Shopper.Domain.Access;
using Shopper.Domain.Catalogue;

namespace Shopper.Domain.Sales;

/// <summary>A discount is taken once off the whole line. A new unit price always needs a reason.</summary>
public sealed record LineAdjustment(Guid LineId, long Amount, string? Reason = null)
{
    public string Permission => Reason is null ? Permissions.Discount : Permissions.OverridePrice;

    public JsonObject Apply(List<DraftLine> lines, References refs, Guid branch, DateTimeOffset at, Guid? manager)
    {
        var index = lines.FindIndex(l => l.Id == LineId);
        if (index < 0)
            throw new RuleException("LINE_UNKNOWN", "That line is no longer in the basket.");
        var line = lines[index];
        var audit = new JsonObject { ["lineId"] = LineId.ToString() };
        if (Reason is null)
        {
            if (manager is not null)
                throw new RuleException("FORBIDDEN", "Only a cashier with discount permission can do this.");
            lines[index] = line with { Discount = Amount };
            audit["discount"] = Amount;
        }
        else
        {
            if (line.Label?.Kind == LabelKinds.Price)
                throw new RuleException("OVERRIDE_INVALID", "The price is printed on the label. Scan a new label instead.");
            if (Amount is < 0 or > Money.Max || Reason.Trim().Length is 0 or > 500)
                throw new RuleException("OVERRIDE_INVALID", "Enter a unit price and a reason of up to 500 characters.");
            var list = refs.PriceAt(line.ProductId, branch, at)?.Amount;
            var cleared = Amount == list;
            if (cleared && line.Override is null)
                throw new RuleException("OVERRIDE_INVALID", "That is already the list price.");
            lines[index] = line with { Override = cleared ? null : new(Amount, Reason.Trim(), manager) };
            audit["before"] = line.Override?.Price ?? list;
            audit["unitPrice"] = Amount;
            audit["cleared"] = cleared;
            audit["quantityThousandths"] = line.QuantityThousandths;
            audit["reason"] = Reason.Trim();
            audit["approverId"] = manager?.ToString();
        }
        Quoting.Line(refs, branch, at, lines[index]);
        return audit;
    }
}
