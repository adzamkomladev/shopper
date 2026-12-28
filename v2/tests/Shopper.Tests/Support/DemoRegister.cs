using Shopper.Application.Registers;
using Shopper.Application.Setup;
using Shopper.Contracts;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Tests.Support;

/// <summary>The demo shop on a new database, with one register enrolled the way a manager enrols it.</summary>
public sealed record DemoRegister(RegisterScope Scope, string Token, ReceiptCodes Codes)
{
    public static async Task<(Shop Shop, DemoRegister Register)> CreateAsync(Database database, bool browser = false)
    {
        await Migrator.ApplyAsync(database.Source);
        var shop = new Shop(database);
        var orgId = (await new DemoShop(shop.Commands, database.Source).CreateAsync("test", default))!.Value;
        var branchId = Guid.Parse(await database.OneAsync("SELECT id FROM branch"));
        var enrollment = new Enrollment(shop.Commands);
        var code = await enrollment.IssueAsync(new CommandContext(orgId, "test"), branchId, default);
        var (made, _, _) = await enrollment.ConsumeAsync(new EnrollRequest(orgId, code.Code, "Till 1"), "test", browser, default);
        var scope = new RegisterScope(orgId, made!.DeviceId, made.BranchId, made.StoreId);
        return (shop, new DemoRegister(scope, made.DeviceToken, made.ReceiptCodes));
    }

    /// <summary>The headers a till sends.</summary>
    public void Authorize(IDictionary<string, string> headers)
    {
        headers["Authorization"] = $"Bearer {Token}";
        headers[Protocol.DeviceHeader] = Scope.DeviceId.ToString();
    }

    public async Task<LoginResponse> SignInAsync(Shop shop, Database database, string name, string pin)
    {
        var userId = Guid.Parse(await database.OneAsync($"SELECT id FROM \"user\" WHERE name = '{name}'"));
        var request = new LoginRequest(Scope.DeviceId, Token, userId, pin);
        return (await new CashierLogin(shop.Commands, database.Source).SignInAsync(Scope, request, "test", default)).Session!;
    }
}
