using System.Text.Json;
using Npgsql;
using Shopper.Contracts;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

/// <summary>A browser register's open basket as it is stored. The browser only shows it: every change is made here.</summary>
public sealed record Basket(Guid Id, int Revision, List<DraftLine> Lines, List<SaleTender> Tenders, Guid? CustomerId)
{
    internal static Basket Empty => new(Guid.CreateVersion7(), 0, [], [], null);

    internal static Task<Basket?> FindAsync(NpgsqlConnection db, Cashier cashier, CancellationToken ct) =>
        db.FirstAsync(
            $"""
            SELECT id, revision, lines::text, tenders::text, customer_id FROM register_basket
            WHERE org_id = {cashier.OrgId} AND device_id = {cashier.Register.DeviceId} AND cashier_id = {cashier.UserId}
              AND sold_at IS NULL AND held_at IS NULL
            """,
            Read,
            ct
        );

    internal static Basket Read(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0),
            r.GetInt32(1),
            JsonSerializer.Deserialize(r.GetString(2), BasketJson.Default.ListDraftLine)!,
            JsonSerializer.Deserialize(r.GetString(3), BasketJson.Default.ListSaleTender)!,
            r.Maybe<Guid>(4)
        );

    /// <summary>Stores the basket one revision on, so a page that shows the old one cannot charge it.</summary>
    internal Task SaveAsync(CommandScope scope, Cashier cashier, CancellationToken ct)
    {
        var lines = JsonSerializer.SerializeToNode(Lines, BasketJson.Default.ListDraftLine);
        var tenders = JsonSerializer.SerializeToNode(Tenders, BasketJson.Default.ListSaleTender);
        return scope.Db.ExecuteAsync(
            $"""
            INSERT INTO register_basket (id, org_id, device_id, cashier_id, revision, lines, tenders, customer_id)
            VALUES ({Id}, {scope.OrgId}, {cashier.Register.DeviceId}, {cashier.UserId}, {Revision + 1}, {lines}, {tenders},
              {CustomerId})
            ON CONFLICT (id) DO UPDATE SET revision = excluded.revision, lines = excluded.lines, tenders = excluded.tenders,
              customer_id = excluded.customer_id, updated_at = now()
            """,
            ct
        );
    }

    internal AuditDetails Audit(System.Text.Json.Nodes.JsonObject payload) => new(payload) { Entity = "basket", EntityId = Id };
}

/// <summary>The person selling on a browser register, and the proof that opened their session.</summary>
public sealed record Cashier(Registers.RegisterScope Register, Guid UserId, Guid SessionId, string Proof)
{
    public Guid OrgId => Register.OrgId;

    public CommandContext Context(string appVersion) =>
        Register.Context(appVersion) with
        {
            ActorId = UserId,
            DeviceTime = DateTimeOffset.UtcNow,
        };

    /// <summary>The same person as a sale or refund names them.</summary>
    internal Register Seller(string appVersion) =>
        new(OrgId, Register.StoreId, Register.BranchId, Register.DeviceId, UserId, SessionId, appVersion);
}
