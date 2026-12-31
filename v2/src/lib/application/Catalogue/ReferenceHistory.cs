using System.Text.Json;
using Shopper.Domain;
using Shopper.Domain.Catalogue;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Catalogue;

/// <summary>For a late upload, the first edit after the sale holds the value the till used before that edit.</summary>
internal static class ReferenceHistory
{
    internal static async Task<string?> SellerTinAsync(
        CommandScope scope,
        DateTimeOffset at,
        string? current,
        CancellationToken ct
    )
    {
        var before = await PreviousAsync(scope, "tin", "", at, ct);
        return before == "" ? null : before ?? current;
    }

    internal static async Task<bool> RegisteredAsync(
        CommandScope scope,
        DateTimeOffset at,
        DateOnly day,
        bool current,
        CancellationToken ct
    )
    {
        var before = await PreviousAsync(scope, "vat", "", at, ct);
        return before is null ? current : before != "" && DateOnly.ParseExact(before, "yyyy-MM-dd") <= day;
    }

    internal static async Task<LabelMapping?> MappingAsync(
        CommandScope scope,
        string prefix,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        var before = await PreviousAsync(scope, "mapping", prefix, at, ct);
        if (before is not null)
            return before == "" ? null : JsonSerializer.Deserialize(before, DomainJson.Default.LabelMapping);
        var mappings = await CatalogueReader.LabelMappingsAsync(scope.Db, scope.OrgId, ct);
        return mappings.FirstOrDefault(m => m.Prefix.ToString() == prefix);
    }

    internal static async Task<bool> KnownAsync(
        CommandScope scope,
        string item,
        Guid product,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        var before = await PreviousAsync(scope, "barcode", item, at, ct);
        if (before is not null)
            return before == product.ToString();
        return await scope.Db.FirstAsync(
            $"SELECT true FROM product_barcode WHERE org_id={scope.OrgId} AND product_id={product} AND code={item}",
            r => r.GetBoolean(0),
            ct
        );
    }

    internal static Task RememberAsync(CommandScope scope, string kind, string lookup, string previous, CancellationToken ct) =>
        scope.Db.ExecuteAsync(
            $"""
            INSERT INTO sale_reference_history(org_id,id,kind,lookup,previous)
            VALUES({scope.OrgId},{Guid.CreateVersion7()},{kind},{lookup},{previous})
            """,
            ct
        );

    private static Task<string?> PreviousAsync(
        CommandScope scope,
        string kind,
        string lookup,
        DateTimeOffset at,
        CancellationToken ct
    ) =>
        scope.Db.FirstAsync(
            $"""
            SELECT previous FROM sale_reference_history
            WHERE org_id={scope.OrgId} AND kind={kind} AND lookup={lookup} AND ended_at>{at}
            ORDER BY ended_at,id LIMIT 1
            """,
            r => r.GetString(0),
            ct
        );
}
