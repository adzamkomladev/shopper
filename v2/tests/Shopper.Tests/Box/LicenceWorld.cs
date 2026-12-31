using Shopper.Application.Registers;
using Shopper.Application.Setup;
using Shopper.Contracts;
using Shopper.Persistence;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

internal static class LicenceWorld
{
    public static async Task<(Shop Shop, DemoRegister Register)> CreateAsync(Database database)
    {
        await Migrator.ApplyAsync(database.Source);
        var shop = new Shop(database);
        var org = Guid.Parse("0197a000-0000-7000-8000-0000000000c2");
        var terms = new BoxTerms(org, 1, "Test licence");
        var commands = new CommandRunner(database.Source, new RecordingOutbox(), licence: () => terms);
        Assert.Equal(org, await new DemoShop(commands, database.Source).CreateAsync("test", default));
        var branch = Guid.Parse(await database.OneAsync("SELECT id FROM branch"));
        var enrollment = new Enrollment(shop.Commands);
        var code = await enrollment.IssueAsync(new CommandContext(org, "test"), branch, default);
        var (made, _, _) = await enrollment.ConsumeAsync(new EnrollRequest(org, code.Code, "Till 1"), "test", false, default);
        Assert.NotNull(made);
        return (
            shop,
            new DemoRegister(
                new RegisterScope(org, made.DeviceId, made.BranchId, made.StoreId),
                made.DeviceToken,
                made.ReceiptCodes
            )
        );
    }
}
