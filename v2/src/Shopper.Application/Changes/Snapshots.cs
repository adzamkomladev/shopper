using System.Data;
using Npgsql;
using Shopper.Application.Catalogue;
using Shopper.Application.Customers;
using Shopper.Contracts;
using Shopper.Persistence;

namespace Shopper.Application.Changes;

/// <summary>Everything a register needs to sell, and the cursor to follow changes from.</summary>
public static class Snapshots
{
    public static async Task<SnapshotResponse> BuildAsync(NpgsqlDataSource source, Guid orgId, Guid storeId, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var transaction = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        // Sales advance the store sequence too, even if the catalogue has not changed.
        var cursor = await ChangeFeed.HeadAsync(db, orgId, storeId, ct);
        return new SnapshotResponse(
            ChangeFeed.Version,
            orgId,
            storeId,
            cursor.ToString(),
            new SnapshotReference(
                await CatalogueReader.ProductsAsync(db, orgId, null, ct),
                await CatalogueReader.PricesAsync(db, orgId, storeId, null, ct),
                await CatalogueReader.TaxRulesAsync(db, orgId, ct),
                await CatalogueReader.LabelMappingsAsync(db, orgId, ct),
                await CatalogueReader.SettingsAsync(db, orgId, ct),
                await CustomerReader.ActiveAsync(db, orgId, ct)
            )
        );
    }
}
