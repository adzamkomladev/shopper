namespace Shopper.Contracts;

/// <summary>Someone who can allow a cashier's action with their PIN, also while the till is offline.</summary>
public sealed record Approver(Guid UserId, string Name, string PinHash, IReadOnlyList<string> Permissions);

/// <param name="Staff">Who may still sign in at the register's branch.</param>
public sealed record ApproverList(IReadOnlyList<Approver> Approvers, IReadOnlyList<Guid> Staff);
