using System.Text.Json.Serialization;
using Shopper.Domain.Catalogue;

namespace Shopper.Domain.Sales;

/// <summary>The dated rates a line was taxed at, copied onto it so a later rule never changes a past sale.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TaxRates(Guid Id, DateOnly EffectiveFrom, int VatBps, int NhilBps, int GetfundBps, int CovidBps)
{
    public static TaxRates From(TaxRule rule) =>
        new(rule.Id, rule.EffectiveFrom, rule.VatBps, rule.NhilBps, rule.GetfundBps, rule.CovidBps);

    [JsonIgnore]
    public int Total => VatBps + NhilBps + GetfundBps + CovidBps;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TaxSnapshot(
    TaxRates Rule,
    DateOnly On,
    string TaxClass,
    string PriceMode,
    bool Registered,
    long QuantityThousandths,
    long UnitPrice,
    long Discount,
    long Base,
    long Vat,
    long Nhil,
    long Getfund,
    long Covid,
    long Gross,
    long RoundingAdjustment
);

/// <summary>What a line is taxed from. An unregistered shop charges no VAT or levies.</summary>
public sealed record TaxInput(
    TaxRates Rule,
    DateOnly On,
    string TaxClass,
    string PriceMode,
    bool Registered,
    long UnitPrice,
    long QuantityThousandths
);

public static class Tax
{
    /// <summary>Unit price × quantity − discount, taxed. The discount comes off before tax in either price mode.</summary>
    public static TaxSnapshot Line(TaxInput input, long discount = 0)
    {
        var amount = Money.MulQuantity(input.UnitPrice, input.QuantityThousandths);
        if (discount < 0 || discount > amount)
            throw new RuleException("DISCOUNT_INVALID", "The discount is more than the line's price.");
        return Breakdown(input, Money.Subtract(amount, discount), discount);
    }

    /// <summary>A price label says what the customer pays, so its tax is always extracted from that gross.</summary>
    public static TaxSnapshot FromGross(TaxInput input, long gross, long discount)
    {
        if (discount < 0 || discount > gross)
            throw new RuleException("DISCOUNT_INVALID", "The discount is more than the line's price.");
        return Breakdown(input with { PriceMode = PriceModes.Inclusive }, Money.Subtract(gross, discount), discount);
    }

    private static TaxSnapshot Breakdown(TaxInput input, long taxable, long discount)
    {
        if (input.QuantityThousandths <= 0)
            throw new RuleException("QUANTITY_INVALID", "Enter a quantity above zero.");
        if (input.Rule.EffectiveFrom > input.On)
            throw new RuleException("TAX_RULE_MISSING", "The tax rule is not yet in effect.");
        var charged = input is { TaxClass: TaxClasses.Standard, Registered: true };
        var rates = charged ? input.Rule : input.Rule with { VatBps = 0, NhilBps = 0, GetfundBps = 0, CovidBps = 0 };
        var inclusive = input.PriceMode == PriceModes.Inclusive;
        var net = inclusive ? Money.MulRatio(taxable, 10_000, 10_000 + rates.Total) : taxable;
        var vat = Money.MulRate(net, rates.VatBps);
        var nhil = Money.MulRate(net, rates.NhilBps);
        var getfund = Money.MulRate(net, rates.GetfundBps);
        var covid = Money.MulRate(net, rates.CovidBps);
        var calculated = Money.Sum([net, vat, nhil, getfund, covid]);
        var gross = inclusive ? taxable : calculated;
        return new TaxSnapshot(
            input.Rule,
            input.On,
            input.TaxClass,
            input.PriceMode,
            input.Registered,
            input.QuantityThousandths,
            input.UnitPrice,
            discount,
            net,
            vat,
            nhil,
            getfund,
            covid,
            gross,
            Money.Subtract(gross, calculated)
        );
    }
}
