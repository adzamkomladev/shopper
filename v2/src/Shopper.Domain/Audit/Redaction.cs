using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Shopper.Domain.Audit;

/// <summary>The log can never be rewritten, so secrets never enter it and a phone, TIN or Ghana Card keeps its last four only.</summary>
public static partial class Redaction
{
    [GeneratedRegex(
        "(^|_)(pin|passwords?|secrets?|tokens?|credentials?|authorization|cookies?|api_key|private_key|signing_key|access_key|session_key|otp|id_number|card_number)(_|$)",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex Secret();

    [GeneratedRegex("(^|_)(phones?|msisdn|mobile|whatsapp|momo_number|tin|ghana_card)(_|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Personal();

    [GeneratedRegex("([a-z])([A-Z])")]
    private static partial Regex Hump();

    public static JsonNode? Redact(JsonNode? node) =>
        node switch
        {
            JsonArray array => new JsonArray([.. array.Select(Redact)]),
            JsonObject record => new JsonObject(record.Select(p => KeyValuePair.Create(p.Key, Field(p.Key, p.Value)))),
            _ => node?.DeepClone(),
        };

    private static JsonNode? Field(string key, JsonNode? value)
    {
        var name = Hump().Replace(key, "$1_$2");
        if (Secret().IsMatch(name))
            return "[REDACTED]";
        return Personal().IsMatch(name) ? Mask(value) : Redact(value);
    }

    private static JsonNode? Mask(JsonNode? value)
    {
        if (value is JsonArray array)
            return new JsonArray([.. array.Select(Mask)]);
        if (value?.GetValueKind() != JsonValueKind.String)
            return Redact(value);
        var text = value.GetValue<string>();
        var hidden = Math.Max(text.Length - 4, 0);
        return new string('•', hidden) + text[hidden..];
    }
}
