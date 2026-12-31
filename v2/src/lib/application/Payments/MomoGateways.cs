using Npgsql;
using Shopper.Persistence;

namespace Shopper.Application.Payments;

/// <summary>The shop chooses a provider when a payment starts. Its stored choice survives a later settings change.</summary>
public sealed class MomoGateways(IMomoProvider paystack, Hubtel? hubtel = null)
{
    public IMomoCollection? For(string? name) =>
        name switch
        {
            "paystack" when paystack.Ready => paystack,
            "hubtel" => hubtel,
            _ => null,
        };

    public async Task<bool> AvailableAsync(NpgsqlConnection db, Guid org, CancellationToken ct) =>
        For(await db.FirstAsync($"SELECT momo_provider FROM org WHERE id={org}", r => r.GetString(0), ct)) is not null;
}
