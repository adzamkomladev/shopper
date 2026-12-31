using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementImportTests
{
    private const string Rows = "SKU,Name,Selling Price,Tax Class\nM100,Mango,9.25,standard\nM101,Orange,4.50,standard";

    [Fact]
    public async Task Owner_previews_then_commits_a_catalogue_import_once_and_a_duplicate_row_is_rejected()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        DeskEdit Request(string rows, string version = "") =>
            new("catalogue", "import", Guid.CreateVersion7(), "", version, new() { ["rows"] = rows });
        var preview = await client.SubmitAsync(Request(Rows), owner.Token);
        Assert.Contains("2 to create", preview.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0 to update", preview.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0 unchanged", preview.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(preview.Preview));
        Assert.Equal(
            "0",
            await database.OneAsync(
                $"SELECT count(*) FROM product WHERE org_id='{register.Scope.OrgId}' AND sku IN ('M100','M101')"
            )
        );
        var commit = Request(Rows, preview.Preview!);
        await client.SubmitAsync(commit, owner.Token);
        await client.SubmitAsync(commit, owner.Token);
        Assert.Equal(
            "2",
            await database.OneAsync(
                $"SELECT count(*) FROM product WHERE org_id='{register.Scope.OrgId}' AND sku IN ('M100','M101')"
            )
        );
        Assert.Equal(
            "92500,45000",
            await database.OneAsync(
                $"SELECT string_agg(p.amount::text,',' ORDER BY d.sku) FROM price p JOIN product d ON d.id=p.product_id AND d.org_id=p.org_id WHERE d.org_id='{register.Scope.OrgId}' AND d.sku IN ('M100','M101')"
            )
        );
        var duplicate = Rows + "\nM100,Another,2.00,standard";
        var bad = await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Request(duplicate), owner.Token));
        Assert.Equal("MALFORMED", bad.Code);
        Assert.Equal(
            "2",
            await database.OneAsync(
                $"SELECT count(*) FROM product WHERE org_id='{register.Scope.OrgId}' AND sku IN ('M100','M101')"
            )
        );
        var hundred =
            "SKU,Name,Selling Price,Tax Class\n"
            + string.Join("\n", Enumerable.Range(1, 100).Select(n => $"B{n:000},Item {n},1.00,standard"));
        var large = await client.SubmitAsync(Request(hundred), owner.Token);
        Assert.Contains("100 to create", large.Message, StringComparison.OrdinalIgnoreCase);
        var tooMany = hundred + "\nB101,Extra,1.00,standard";
        Assert.Equal(
            "MALFORMED",
            (await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Request(tooMany), owner.Token))).Code
        );
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Request(Rows), cashier.Token));
    }

    [Fact]
    public async Task Changed_catalogue_makes_an_import_preview_stale_without_partial_writes()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        const string rows =
            "SKU\tName\tSelling Price\tTax Class\nMILO-400\tMilo renamed\t70.00\tstandard\nM102\tPear\t6.00\tstandard";
        var preview = await client.SubmitAsync(
            new DeskEdit("catalogue", "import", Guid.CreateVersion7(), "", "", new() { ["rows"] = rows }),
            owner.Token
        );
        Assert.Contains("1 to create", preview.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1 to update", preview.Message, StringComparison.OrdinalIgnoreCase);
        var product = Assert.Single((await client.DeskAsync("catalogue", "MILO-400", "", 0, owner.Token)).Rows);
        var action = Assert.Single(product.Actions, item => item.Key == "edit");
        var values = action.Fields.ToDictionary(field => field.Key, field => field.Value);
        values["name"] = "Milo changed elsewhere";
        await client.SubmitAsync(
            new DeskEdit("catalogue", "edit", Guid.CreateVersion7(), product.Id, product.Version, values),
            owner.Token
        );
        var refused = await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit("catalogue", "import", Guid.CreateVersion7(), "", preview.Preview!, new() { ["rows"] = rows }),
                owner.Token
            )
        );
        Assert.Equal("CONFLICT", refused.Code);
        Assert.Equal(
            "Milo changed elsewhere",
            await database.OneAsync($"SELECT name FROM product WHERE org_id='{register.Scope.OrgId}' AND sku='MILO-400'")
        );
        Assert.Equal(
            "0",
            await database.OneAsync($"SELECT count(*) FROM product WHERE org_id='{register.Scope.OrgId}' AND sku='M102'")
        );
        var fresh = await client.SubmitAsync(
            new DeskEdit("catalogue", "import", Guid.CreateVersion7(), "", "", new() { ["rows"] = rows }),
            owner.Token
        );
        await client.SubmitAsync(
            new DeskEdit("catalogue", "import", Guid.CreateVersion7(), "", fresh.Preview!, new() { ["rows"] = rows }),
            owner.Token
        );
        Assert.Equal(
            "Milo renamed",
            await database.OneAsync($"SELECT name FROM product WHERE org_id='{register.Scope.OrgId}' AND sku='MILO-400'")
        );
        Assert.Equal(
            "1",
            await database.OneAsync($"SELECT count(*) FROM product WHERE org_id='{register.Scope.OrgId}' AND sku='M102'")
        );
        Assert.Equal(
            "700000",
            await database.OneAsync(
                $"SELECT p.amount FROM price p JOIN product d ON d.id=p.product_id AND d.org_id=p.org_id WHERE d.org_id='{register.Scope.OrgId}' AND d.sku='MILO-400' ORDER BY p.valid_from DESC,p.id DESC LIMIT 1"
            )
        );
        var wrongTax = "SKU,Name,Selling Price,Tax Class\nMILO-400,Milo,70.00,exempt";
        Assert.Equal(
            "MALFORMED",
            (
                await Assert.ThrowsAsync<ServerRefused>(() =>
                    client.SubmitAsync(
                        new DeskEdit("catalogue", "import", Guid.CreateVersion7(), "", "", new() { ["rows"] = wrongTax }),
                        owner.Token
                    )
                )
            ).Code
        );
    }

    [Fact]
    public async Task Tsv_existing_product_may_end_in_an_empty_tax_class_cell()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        const string rows = "SKU\tName\tSelling Price\tTax Class\nMILO-400\tMilo updated\t70.00\t";
        var preview = await client.SubmitAsync(
            new DeskEdit("catalogue", "import", Guid.CreateVersion7(), "", "", new() { ["rows"] = rows }),
            owner.Token
        );
        Assert.Contains("1 to update", preview.Message, StringComparison.OrdinalIgnoreCase);
        await client.SubmitAsync(
            new DeskEdit("catalogue", "import", Guid.CreateVersion7(), "", preview.Preview!, new() { ["rows"] = rows }),
            owner.Token
        );
        Assert.Equal(
            "Milo updated",
            await database.OneAsync($"SELECT name FROM product WHERE org_id='{register.Scope.OrgId}' AND sku='MILO-400'")
        );
    }
}
