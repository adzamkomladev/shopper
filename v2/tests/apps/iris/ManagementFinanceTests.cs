using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementFinanceTests
{
    [Fact]
    public async Task Store_settings_tax_and_transfer_are_audited_and_retries_do_not_post_twice()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        async Task<DeskView> Read(string section) => await client.DeskAsync(section, "", "", 0, owner.Token);
        async Task<DeskEdit> Submit(string section, string actionKey, DeskRow? row, Dictionary<string, string> input)
        {
            var action = Assert.Single(row?.Actions ?? (await Read(section)).Actions, item => item.Key == actionKey);
            var fields = action.Fields.ToDictionary(field => field.Key, field => field.Value);
            foreach (var item in input)
                fields[item.Key] = item.Value;
            var edit = new DeskEdit(section, actionKey, Guid.CreateVersion7(), row?.Id ?? "", row?.Version ?? "", fields);
            await client.SubmitAsync(edit, owner.Token);
            await client.SubmitAsync(edit, owner.Token);
            return edit;
        }
        var settings = await Read("settings");
        var store = Assert.Single(settings.Rows, row => row.Id == register.Scope.StoreId.ToString());
        await Submit(
            "settings",
            "edit",
            store,
            new()
            {
                ["name"] = "Makola Day 4",
                ["opens"] = "08:15",
                ["closes"] = "20:30",
            }
        );
        Assert.Equal(
            "Makola Day 4|08:15:00|20:30:00",
            await database.OneAsync(
                $"SELECT concat_ws('|',name,opens_at,closes_at) FROM store WHERE id='{register.Scope.StoreId}'"
            )
        );
        var effective = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10).ToString("yyyy-MM-dd");
        await Submit(
            "tax",
            "add",
            null,
            new()
            {
                ["date"] = effective,
                ["vat"] = "1500",
                ["nhil"] = "250",
                ["getfund"] = "250",
                ["covid"] = "0",
                ["source"] = "Day 4 fixture",
            }
        );
        Assert.Equal(
            "1",
            await database.OneAsync(
                $"SELECT count(*) FROM tax_rule WHERE org_id='{register.Scope.OrgId}' AND effective_from='{effective}' AND vat_bps=1500 AND nhil_bps=250 AND getfund_bps=250 AND covid_bps=0"
            )
        );
        var finance = await Read("finance");
        var transfer = Assert.Single(finance.Actions, action => action.Key == "transfer");
        var debit = transfer
            .Fields.Single(field => field.Key == "debit")
            .Options!.First(option => option.Label.Contains("Cash", StringComparison.OrdinalIgnoreCase))
            .Value;
        var credit = transfer.Fields.Single(field => field.Key == "credit").Options!.First(option => option.Value != debit).Value;
        var saved = await Submit(
            "finance",
            "transfer",
            null,
            new()
            {
                ["debit"] = debit,
                ["credit"] = credit,
                ["amount"] = "5.25",
                ["memo"] = "Day 4 transfer",
            }
        );
        Assert.Equal(
            "1|0|105000",
            await database.OneAsync(
                $"SELECT concat_ws('|',count(DISTINCT e.id),sum(l.amount),sum(abs(l.amount))) FROM journal_entry e JOIN journal_line l ON l.entry_id=e.id AND l.org_id=e.org_id WHERE e.org_id='{register.Scope.OrgId}' AND e.source_id='{saved.RequestId}'"
            )
        );
        Assert.True(
            int.Parse(
                await database.OneAsync(
                    $"SELECT count(*) FROM audit_log WHERE org_id='{register.Scope.OrgId}' AND created_at >= now() - interval '1 minute'"
                )
            ) >= 3
        );
        Assert.NotEmpty((await Read("reports")).Sections);
    }
}
