using System.Text.Json;
using Npgsql;
using Shopper.Application.Catalogue;
using Shopper.Domain.Sales;
using Shopper.Persistence;

namespace Shopper.Application.Checkout;

/// <summary>A browser register's open basket, priced now. The browser only shows it: every change is made here.</summary>
public sealed record Basket(Guid Id, int Revision, List<DraftLine> Lines)
{
    public static async Task<(Basket Basket, Quote Quote, string Rounding)> ReadAsync(
        NpgsqlConnection db,
        Cashier cashier,
        CancellationToken ct
    )
    {
        var basket = await FindAsync(db, cashier, ct) ?? new Basket(Guid.CreateVersion7(), 0, []);
        var refs = await CatalogueReader.ReferencesAsync(db, cashier.OrgId, [.. basket.Lines.Select(l => l.ProductId)], ct);
        var quote = Quoting.Basket(refs, cashier.Register.BranchId, DateTimeOffset.UtcNow, basket.Lines);
        return (basket, quote, refs.Settings.CashRounding);
    }

    internal static Task<Basket?> FindAsync(NpgsqlConnection db, Cashier cashier, CancellationToken ct) =>
        db.FirstAsync(
            $"""
            SELECT id, revision, lines::text FROM register_basket
            WHERE org_id = {cashier.OrgId} AND device_id = {cashier.Register.DeviceId} AND cashier_id = {cashier.UserId}
              AND sold_at IS NULL
            """,
            r => new Basket(
                r.GetGuid(0),
                r.GetInt32(1),
                JsonSerializer.Deserialize(r.GetString(2), BasketJson.Default.ListDraftLine)!
            ),
            ct
        );
}

/// <summary>The person selling on a browser register, and the proof that opened their session.</summary>
public sealed record Cashier(Registers.RegisterScope Register, Guid UserId, Guid SessionId, string Proof)
{
    public Guid OrgId => Register.OrgId;
}
