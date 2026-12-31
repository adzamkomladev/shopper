using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Shopper.Domain.Customers;

public static class CustomerKinds
{
    public const string Individual = "individual";
    public const string Business = "business";
}

/// <summary>The customer as a sale remembers them, whatever is edited later.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaleCustomer(Guid Id, string Name, string Phone, string Kind, string? BusinessName, string? Tin)
{
    /// <summary>What a VAT invoice calls the buyer.</summary>
    [JsonIgnore]
    public string LegalName => BusinessName ?? Name;

    internal bool IsReadable => Name.Length <= 200 && Phone.Length <= 32 && Kind.Length <= 20;
}

/// <summary>A customer as tills receive them.</summary>
public sealed record Customer(
    Guid Id,
    Guid OrgId,
    string Name,
    string Phone,
    string Kind,
    string? BusinessName,
    string? Tin,
    int Version,
    DateTimeOffset? ArchivedAt,
    Guid? MergedIntoId
)
{
    [JsonIgnore]
    public CustomerFields Fields => new(Name, Phone, Kind, BusinessName, Tin);

    public SaleCustomer OnSale() => new(Id, Name, Phone, Kind, BusinessName, Tin);
}

/// <summary>What a person types about a customer.</summary>
public sealed partial record CustomerFields(string Name, string Phone, string Kind, string? BusinessName, string? Tin)
{
    [GeneratedRegex(@"^(?:0[0-9]{9}|\+?233[0-9]{9})\z")]
    private static partial Regex GhanaPhone();

    [GeneratedRegex(@"^(?:[A-Z][0-9]{10}|GHA-[0-9]{9}-[0-9])\z")]
    private static partial Regex GhanaTin();

    public static bool ValidTin(string value) => GhanaTin().IsMatch(value);

    /// <summary>The number as it is stored, 0XXXXXXXXX, or null when it is not a Ghana number.</summary>
    public static string? NormalPhone(string? typed)
    {
        var digits = string.Concat((typed ?? "").Where(c => !char.IsWhiteSpace(c) && c != '-'));
        return GhanaPhone().IsMatch(digits) ? $"0{digits[^9..]}" : null;
    }

    /// <summary>Trimmed and normalised, or refused with what to fix.</summary>
    public CustomerFields Checked()
    {
        var (name, business, tin) = (Name.Trim(), Blank(BusinessName), Blank(Tin)?.ToUpperInvariant());
        if (name.Length is 0 or > 200)
            throw Refused("Enter the customer's name.");
        if (NormalPhone(Phone) is not { } phone)
            throw Refused("Enter a Ghana phone number, for example 024 123 4567.");
        if (Kind is not (CustomerKinds.Individual or CustomerKinds.Business))
            throw Refused("Choose a person or a business.");
        if (Kind == CustomerKinds.Business && business is null or { Length: > 200 })
            throw Refused("Enter the business name.");
        if (tin is not null && !ValidTin(tin))
            throw Refused("Enter a TIN like C0012345678, or a Ghana Card number like GHA-123456789-0.");
        return new CustomerFields(name, phone, Kind, business, tin);
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static RuleException Refused(string message) => new("INVALID_CUSTOMER", message);
}
