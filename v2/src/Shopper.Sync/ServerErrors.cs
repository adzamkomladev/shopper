namespace Shopper.Sync;

/// <summary>Nothing answered, or what answered was broken. The same request may work later.</summary>
/// <param name="sent">False when the request never left: whatever it asked for was not done.</param>
public sealed class ServerUnreachable(string message, Exception? cause = null, bool sent = true) : Exception(message, cause)
{
    public bool Sent { get; } = sent;
}

/// <summary>The server answered no, with a reason worth showing.</summary>
public sealed class ServerRefused(int status, string? code, string message, DateTimeOffset? lockedUntil = null)
    : Exception(message)
{
    public int Status { get; } = status;
    public string? Code { get; } = code;
    public DateTimeOffset? LockedUntil { get; } = lockedUntil;
}
