using System.Text;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

public sealed class RegisterTests
{
    /// <summary>The published vectors of RFC 7914, section 12: v1's PINs only open if this matches exactly.</summary>
    [Theory]
    [InlineData("", "", 16, 1, 1, "77d6576238657b203b19ca42c18a0497f16b4844e3074ae8dfdffa3fede21442")]
    [InlineData("password", "NaCl", 1024, 8, 16, "fdbabe1c9d3472007856e7190d01e9fe7c6ad7cbc8237830e77376634b373162")]
    public void Scrypt_matches_its_standard(string secret, string salt, int cost, int block, int parallel, string starts) =>
        Assert.StartsWith(
            starts,
            Convert.ToHexStringLower(
                PasswordHash.Scrypt(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(salt), cost, block, parallel, 64)
            )
        );

    [Fact]
    public async Task Guessing_enrolment_codes_locks_them_even_for_the_right_one()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var enrollment = new Enrollment(shop.Commands);
        var context = new CommandContext(register.Scope.OrgId, "test");
        var code = (await enrollment.IssueAsync(context, register.Scope.BranchId, default)).Code;
        var wrong = code == "000000" ? "000001" : "000000";

        var statuses = new List<int>();
        for (var guess = 0; guess < 20 && !statuses.Contains(429); guess++)
            statuses.Add(await TryAsync(wrong));

        Assert.Equal(429, statuses[^1]);
        Assert.Equal(429, await TryAsync(code));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM device"));

        async Task<int> TryAsync(string typed)
        {
            var request = new EnrollRequest(register.Scope.OrgId, typed, "Guesser");
            var (_, _, status) = await enrollment.ConsumeAsync(request, "test", false, default);
            return status;
        }
    }

    /// <summary>Starting twice, or two starts at once, migrates once. A database v2 does not know is left alone.</summary>
    [Fact]
    public async Task Starting_again_changes_nothing_and_a_strange_database_is_refused()
    {
        await using var database = await Database.EmptyAsync();
        await Task.WhenAll(Migrator.ApplyAsync(database.Source), Migrator.ApplyAsync(database.Source));
        await Migrator.ApplyAsync(database.Source);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM org"));

        await using var strange = await Database.EmptyAsync();
        await strange.RunAsync("CREATE TABLE sale (id int); INSERT INTO sale VALUES (7)");
        await Assert.ThrowsAnyAsync<Exception>(() => Migrator.ApplyAsync(strange.Source));
        Assert.Equal("7", await strange.OneAsync("SELECT id FROM sale"));
    }
}
