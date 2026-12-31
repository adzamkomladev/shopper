using Shopper.Contracts;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Selling;

/// <summary>The person signed in on this till, and what they may do until their session ends.</summary>
public sealed record Cashier(LoginResponse Session)
{
    public Guid UserId => Session.UserId;
    public string Name => Session.UserName;

    public bool May(string permission) => Session.Permissions.Contains(permission);

    /// <summary>Checked for every change, so a session that ends in the middle of a sale ends there.</summary>
    /// <returns>The moment to record, by the server's clock.</returns>
    public DateTimeOffset Require(string permission, DateTimeOffset at)
    {
        if (at >= Session.ExpiresAt)
            throw new RuleException("SESSION_ENDED", "Your sign-in has ended. Sign in again; the basket is kept.");
        // The clocks agree to within the length of a request, so a sale just after signing in may look a moment early.
        if (at < Session.IssuedAt.AddMinutes(-1))
            throw new RuleException("SESSION_ENDED", "This computer's clock is wrong. Set it, then sign in again.");
        if (!May(permission))
            throw new RuleException("FORBIDDEN", "Your role does not allow this. Ask a manager.");
        return at < Session.IssuedAt ? Session.IssuedAt : at;
    }

    internal LocalActor Actor(DateTimeOffset deviceTime) => new(UserId, Session.RoleName, deviceTime);

    internal Register On(Registers.RegisterFile register, string appVersion) =>
        new(register.OrgId, register.StoreId, register.BranchId, register.DeviceId, UserId, Session.Id, appVersion);
}
