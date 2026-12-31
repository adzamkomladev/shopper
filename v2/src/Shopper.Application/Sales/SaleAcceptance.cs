using System.Text.Json.Nodes;
using Shopper.Application.Changes;
using Shopper.Application.Customers;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Sales;

/// <summary>
/// The one way a sale enters the books. A register may send the same sale any number of times: the first is recorded,
/// every other answers with what was recorded.
/// </summary>
public sealed class SaleAcceptance(CommandRunner commands)
{
    public Task<AcceptedSale> AcceptAsync(RegisterScope register, SaleEvent sale, string proof, CancellationToken ct) =>
        commands.RunAsync(
            "sale.accept",
            ContextOf(register, sale.Sale),
            scope => AcceptAsync(scope, register, sale, proof, ct),
            ct
        );

    internal static CommandContext ContextOf(RegisterScope register, SaleSnapshot sale) =>
        register.Context(sale.AppVersion) with
        {
            ActorId = sale.CashierId,
            DeviceTime = sale.DeviceTime,
        };

    /// <summary>For a command that already holds the shop's lock, such as a browser checkout's charge.</summary>
    internal static async Task<Outcome<AcceptedSale>> AcceptAsync(
        CommandScope scope,
        RegisterScope register,
        SaleEvent recorded,
        string proof,
        CancellationToken ct
    )
    {
        var sale = recorded.Sale;
        var hash = SaleEvents.ContentHash(sale);
        var saved = await scope.Db.FirstAsync(
            $"""
            SELECT content_hash, store_sequence, occurred_at FROM sale
            WHERE org_id = {scope.OrgId} AND device_id = {register.DeviceId} AND local_id = {sale.LocalId}
            """,
            r => new Saved(r.GetString(0), r.Maybe<long>(1), r.Time(2)),
            ct
        );
        // A register whose clock runs ahead cannot sell in the future.
        var now = DateTimeOffset.UtcNow;
        var at = saved?.At ?? IsoTime.Truncate(sale.At < now ? sale.At : now);
        await SaleAuthority.CheckAsync(scope, register, sale, proof, at, ct);
        if (saved is not null && saved.Hash != hash)
            throw new RuleException("CONFLICT", "A different sale was already recorded under this identity.");
        if (saved?.Sequence is { } known)
            return new Outcome<AcceptedSale>(new AcceptedSale(sale.LocalId, known.ToString(), at), null);

        var written = saved is null ? await RecordAsync(scope, recorded, hash, at, ct) : default;
        var sequence = await ChangeFeed.AllocateAsync(scope, sale.StoreId, 1, ct);
        await scope.Db.ExecuteAsync(
            $"UPDATE sale SET store_sequence = {sequence} WHERE org_id = {scope.OrgId} AND id = {sale.Id}",
            ct
        );
        scope.Announce(sale.StoreId, Topics.Sales, sequence);
        if (written.Created is { } created)
            await SaleCustomers.PublishAsync(scope, created, ct);
        var payload = new JsonObject
        {
            ["localId"] = sale.LocalId.ToString(),
            ["occurredAt"] = IsoTime.Format(at),
            ["customerId"] = written.CustomerId?.ToString(),
            ["customerCreated"] = written.Created is not null,
            ["fiscalDocId"] = written.FiscalDocId?.ToString(),
            ["storeId"] = sale.StoreId.ToString(),
            ["sequence"] = sequence.ToString(),
        };
        if (sale.Lines.Any(l => l.Override is not null))
            payload["overrides"] = SaleAuthority.OverrideAudit(sale);
        return new Outcome<AcceptedSale>(
            new AcceptedSale(sale.LocalId, sequence.ToString(), at),
            new AuditDetails(payload) { Entity = "sale", EntityId = sale.LocalId }
        );
    }

    private static async Task<Written> RecordAsync(
        CommandScope scope,
        SaleEvent recorded,
        string hash,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        await SaleReferences.CheckAsync(scope, recorded.Sale, at, ct);
        await SaleTenders.CheckReceiptAsync(
            scope,
            recorded.Sale.DeviceId,
            recorded.Sale.ReceiptNumber,
            recorded.Sale.ReceiptOverflow,
            ct
        );
        var payments = await SaleTenders.CheckAsync(scope, recorded.Sale, ct);
        var (customerId, created) = await SaleCustomers.LinkAsync(scope, recorded.Sale, ct);
        var fiscalDocId = await SaleRecords.WriteAsync(scope, recorded, customerId, hash, at, payments, ct);
        if (customerId is { } id)
            await AccountWakes.OneAsync(scope, id, ct);
        return new Written(fiscalDocId, customerId, created);
    }

    /// <summary>What recording the sale made besides the sale itself.</summary>
    private readonly record struct Written(Guid? FiscalDocId, Guid? CustomerId, Customer? Created);

    private sealed record Saved(string Hash, long? Sequence, DateTimeOffset At);
}
