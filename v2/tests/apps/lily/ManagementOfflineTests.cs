using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class ManagementOfflineTests
{
    [Theory]
    [InlineData("registration")]
    [InlineData("registration-future")]
    [InlineData("registration-change")]
    [InlineData("registration-tin-only")]
    [InlineData("mapping")]
    [InlineData("mapping-add")]
    [InlineData("barcode")]
    public async Task Management_edits_do_not_invalidate_a_queued_offline_sale(string change)
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        if (change == "registration-future")
            await db.RunAsync("UPDATE org SET vat_registered_from=NULL");
        var originalTin = await db.OneAsync("SELECT tin FROM org");
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var cashier = await till.ReadyAsync("Yaw Boateng", "1357");
        await box.KillAsync();
        await till.SellAsync(
            cashier,
            change.StartsWith("registration", StringComparison.Ordinal) ? "6034000120024" : "2000001012369",
            700000
        );
        var originalLine = JsonNode.Parse(await till.OneAsync("SELECT payload FROM sale_line"));
        await box.StartAsync();
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var section =
            change.StartsWith("registration", StringComparison.Ordinal) ? "tax"
            : change.StartsWith("mapping", StringComparison.Ordinal) ? "mappings"
            : "catalogue";
        var view = await client.DeskAsync(section, change == "barcode" ? "TOMATO" : "", "", 0, owner.Token);
        var row =
            change.StartsWith("registration", StringComparison.Ordinal)
                ? view.Rows.Single(x => x.Title == "Business tax settings")
            : change.StartsWith("mapping", StringComparison.Ordinal) ? view.Rows.Single(x => x.Title == "Prefix 20")
            : view.Rows.Single(x => x.Title == "Fresh tomatoes");
        var action =
            change.StartsWith("registration", StringComparison.Ordinal) ? row!.Actions.Single(x => x.Key == "registration")
            : change == "mapping-add" ? view.Actions.Single(x => x.Key == "add")
            : row!.Actions.Single(x => x.Key == "edit");
        var values = action.Fields.ToDictionary(x => x.Key, x => x.Value);
        if (change == "registration")
        {
            values["tin"] = "";
            values["date"] = "";
        }
        if (change is "registration-change" or "registration-tin-only")
            values["tin"] = "C1234567890";
        if (change == "registration-change")
            values["date"] = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1).ToString("yyyy-MM-dd");
        if (change == "registration-future")
            values["date"] = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1).ToString("yyyy-MM-dd");
        if (change.StartsWith("mapping", StringComparison.Ordinal))
            values["prefix"] = "21";
        if (change == "barcode")
            values["barcode"] = "";
        await client.SubmitAsync(
            new DeskEdit(
                section,
                action.Key,
                Guid.CreateVersion7(),
                change == "mapping-add" ? "" : row!.Id,
                change == "mapping-add" ? "" : row!.Version,
                values
            ),
            owner.Token
        );
        if (change.StartsWith("registration", StringComparison.Ordinal))
        {
            var stale = await Assert.ThrowsAsync<ServerRefused>(() =>
                client.SubmitAsync(
                    new DeskEdit(section, action.Key, Guid.CreateVersion7(), row!.Id, row.Version, values),
                    owner.Token
                )
            );
            Assert.Equal("CONFLICT", stale.Code);
        }
        await till.Till.SyncOnceAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM sale"));
        Assert.True(JsonNode.DeepEquals(originalLine, JsonNode.Parse(await db.OneAsync("SELECT payload FROM sale_line"))));
        if (change is "registration" or "registration-change" or "registration-tin-only")
        {
            var receiptTin = await db.OneAsync("SELECT receipt::jsonb #>> '{header,tin}' FROM sale");
            var fiscalTin = await db.OneAsync("SELECT payload::jsonb #>> '{seller,tin}' FROM fiscal_doc");
            Assert.Equal($"{originalTin}|{originalTin}", $"{receiptTin}|{fiscalTin}");
        }
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM journal_entry WHERE source='sale'"));
        Assert.Equal("0", await db.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Equal("0", await till.OneAsync("SELECT count(*) FROM outbox WHERE blocked_reason IS NOT NULL"));
    }
}
