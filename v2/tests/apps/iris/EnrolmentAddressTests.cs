using Shopper.Tests.Support;

namespace Shopper.Tests.Hosted;

public sealed class EnrolmentAddressTests
{
    [Fact]
    public async Task Tills_use_the_hosted_api_and_the_signed_in_shops_code()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await using var iris = await Box.StartHostAsync(
            db,
            "iris",
            new() { ["SHOPPER_API_ORIGIN"] = "https://api.example.test" }
        );
        using var owner = new Browser(iris.Address);
        await owner.PostAsync(
            "/sign-in",
            new
            {
                shopCode = "makola",
                email = "ama@makola.test",
                password = "makola-owner",
            }
        );
        Assert.Contains("https://api.example.test/shop/makola", (await owner.ReadAsync("/tills")).Replace(@"\u002F", "/"));
    }
}
