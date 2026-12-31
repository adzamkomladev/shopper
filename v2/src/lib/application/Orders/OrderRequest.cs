using System.Net.Mail;
using System.Text.Json.Nodes;
using Shopper.Domain;
using Shopper.Domain.Customers;

namespace Shopper.Application.Orders;

public sealed record DeliveryAddress(string Line1, string Area, string City, string? Landmark)
{
    internal JsonObject ToJson() =>
        new()
        {
            ["line1"] = Line1,
            ["area"] = Area,
            ["city"] = City,
            ["landmark"] = Landmark,
        };

    internal static DeliveryAddress From(JsonNode json) =>
        new(Text(json, "line1") ?? "", Text(json, "area") ?? "", Text(json, "city") ?? "", Text(json, "landmark"));

    private static string? Text(JsonNode json, string name) => json[name]?.GetValue<string>();
}

/// <param name="Total">What the page showed. The order is refused rather than placed at any other amount.</param>
public sealed record OrderRequest(
    Guid Key,
    long Total,
    string Fulfilment,
    DateTimeOffset Slot,
    string Name,
    string Phone,
    string? Email,
    DeliveryAddress? Address
)
{
    internal bool Delivered => Fulfilment == "delivery";

    /// <summary>Trimmed and normalised, or refused with what to fix.</summary>
    internal OrderRequest Checked()
    {
        if (Fulfilment is not ("pickup" or "delivery"))
            throw new RuleException("CLOSED", "Choose pickup or delivery.");
        var phone = CustomerFields.NormalPhone(Phone)
            ?? throw new RuleException("CONTACT", "Enter a Ghana phone number, for example 024 123 4567.");
        var email = string.IsNullOrWhiteSpace(Email) ? null : Email.Trim().ToLowerInvariant();
        if (email is { Length: > 120 } || (email is not null && !MailAddress.TryCreate(email, out _)))
            throw new RuleException("CONTACT", "Enter a valid email, or leave it empty.");
        return this with
        {
            Name = Needed(Name, 80, "CONTACT", "Enter your name."),
            Phone = phone,
            Email = email,
            Address = Delivered ? Where(Address) : null,
        };
    }

    internal static DeliveryAddress Where(DeliveryAddress? typed) =>
        new(
            Needed(typed?.Line1, 120, "ADDRESS", "Enter the street or house."),
            Needed(typed?.Area, 80, "ADDRESS", "Enter the area."),
            Needed(typed?.City, 80, "ADDRESS", "Enter the town or city."),
            string.IsNullOrWhiteSpace(typed?.Landmark) ? null : Needed(typed.Landmark, 120, "ADDRESS", "Shorten the landmark.")
        );

    private static string Needed(string? text, int most, string code, string message) =>
        text?.Trim() is { Length: > 0 } trimmed && trimmed.Length <= most ? trimmed : throw new RuleException(code, message);
}
