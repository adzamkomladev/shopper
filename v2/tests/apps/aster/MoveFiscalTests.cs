using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class MoveFiscalTests
{
    [Fact]
    public async Task Restart_during_transfer_keeps_unarchived_fiscal_documents_without_failing_boot()
    {
        await using var database = await Database.CreateAsync();
        var org = await database.OneAsync("SELECT DISTINCT org_id FROM fiscal_doc");
        await database.RunAsync(
            $"""
            UPDATE fiscal_doc SET status='accepted',signature='sig',sdc_counter=7,signed_at=now(),accepted_at=now();
            INSERT INTO cloud_move(org_id,status,cloud_url) VALUES ('{org}','importing','https://destination.example.test');
            """
        );
        var before = await database.OneAsync("SELECT count(*) FROM fiscal_doc WHERE archive_id IS NULL");
        await using var box = await Box.StartAsync(database);
        Assert.True((await box.Http.GetAsync("/health")).IsSuccessStatusCode);
        await box.KillAsync();
        await box.StartAsync();
        Assert.True((await box.Http.GetAsync("/health")).IsSuccessStatusCode);
        Assert.Equal(before, await database.OneAsync("SELECT count(*) FROM fiscal_doc WHERE archive_id IS NULL"));
    }
}
