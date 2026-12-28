namespace Shopper.Domain;

/// <summary>A rule refused the request. <see cref="Code"/> is part of the public contract; the message is for people.</summary>
public sealed class RuleException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
