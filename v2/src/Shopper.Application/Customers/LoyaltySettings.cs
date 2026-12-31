using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

/// <param name="EarnBps">Points earned per amount paid, in basis points of its value: 100 gives back 1%.</param>
/// <param name="PointValue">What one point pays at the till.</param>
/// <param name="ExpiryDays">Days until earned points lapse; 0 never.</param>
public sealed record LoyaltySettings(bool Enabled, int EarnBps, long PointValue, int ExpiryDays)
{
    public static async Task<LoyaltySettings> ReadAsync(NpgsqlConnection db, Guid orgId, CancellationToken ct) =>
        (
            await db.FirstAsync(
                $"SELECT loyalty_enabled, loyalty_earn_bps, loyalty_point_value, loyalty_expiry_days FROM org WHERE id = {orgId}",
                r => new LoyaltySettings(r.GetBoolean(0), r.GetInt32(1), r.GetInt64(2), r.GetInt32(3)),
                ct
            )
        )!;

    internal JsonObject View() =>
        new()
        {
            ["enabled"] = Enabled,
            ["earnBps"] = EarnBps,
            ["pointValue"] = PointValue,
            ["expiryDays"] = ExpiryDays,
        };
}

public sealed class LoyaltyProgramme(CommandRunner commands)
{
    /// <summary>Switching points off keeps every balance; customers can spend them again when it is switched on.</summary>
    public Task<LoyaltySettings> SetAsync(CommandContext context, LoyaltySettings settings, CancellationToken ct)
    {
        return commands.RunAsync(
            "loyalty.settings.set",
            context,
            async scope =>
            {
                var before = await ApplyAsync(scope, settings, ct);
                var audit = new AuditDetails(settings.View())
                {
                    Entity = "org",
                    EntityId = scope.OrgId,
                    Before = before.View(),
                    After = settings.View(),
                };
                return new Outcome<LoyaltySettings>(settings, audit);
            },
            ct
        );
    }

    internal static async Task<LoyaltySettings> ApplyAsync(CommandScope scope, LoyaltySettings settings, CancellationToken ct)
    {
        if (settings is not { EarnBps: >= 0 and <= 10_000, PointValue: >= 0, ExpiryDays: >= 0 and <= 3_650 })
            throw new RuleException("LOYALTY_INVALID", "Check the points settings.");
        if (settings.Enabled && settings is not { EarnBps: > 0, PointValue: > 0 })
            throw new RuleException("LOYALTY_INVALID", "Say how much customers earn and what a point is worth first.");
        var before = await LoyaltySettings.ReadAsync(scope.Db, scope.OrgId, ct);
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE org SET loyalty_enabled = {settings.Enabled}, loyalty_earn_bps = {settings.EarnBps},
              loyalty_point_value = {settings.PointValue}, loyalty_expiry_days = {settings.ExpiryDays}, updated_at = now()
            WHERE id = {scope.OrgId}
            """,
            ct
        );
        await AccountWakes.EveryoneAsync(scope, ct);
        return before;
    }
}
