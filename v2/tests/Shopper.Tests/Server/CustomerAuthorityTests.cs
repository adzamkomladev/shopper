using Shopper.Application.Customers;
using Shopper.Application.Reports;
using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

public sealed class CustomerAuthorityTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Read_only_or_branch_restricted_managers_cannot_change_shopwide_customer_settings(bool readOnly)
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var session = await register.SignInAsync(shop, database, "Yaw Boateng", "1357");
        var context = new CommandContext(register.Scope.OrgId, "test")
        {
            ActorId = session.UserId,
            BranchId = register.Scope.BranchId,
        };
        if (readOnly)
            await database.RunAsync(
                $"INSERT INTO subscription(org_id,billing_day,next_invoice_on,status) VALUES ('{register.Scope.OrgId}',1,current_date+1,'read_only')"
            );
        if (!readOnly)
            await database.RunAsync(
                $"INSERT INTO member_branch(org_id,member_id,branch_id) SELECT org_id,id,'{register.Scope.BranchId}' FROM member WHERE user_id='{session.UserId}'"
            );
        var customer = Guid.Parse(await database.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'"));
        var limit = new CreditLimits(shop.Commands);
        var customers = new CustomerCommands(shop.Commands);
        var loyalty = new LoyaltyProgramme(shop.Commands);
        var refused = await Assert.ThrowsAsync<RuleException>(() => limit.SetAsync(context, customer, 0, false, default));
        Assert.Equal("FORBIDDEN", refused.Code);
        refused = await Assert.ThrowsAsync<RuleException>(() => customers.ArchiveAsync(context, customer, default));
        Assert.Equal("FORBIDDEN", refused.Code);
        await database.RunAsync($"UPDATE customer SET archived_at=now() WHERE id='{customer}'");
        refused = await Assert.ThrowsAsync<RuleException>(() => customers.RestoreAsync(context, customer, default));
        Assert.Equal("FORBIDDEN", refused.Code);
        refused = await Assert.ThrowsAsync<RuleException>(() =>
            loyalty.SetAsync(context, new LoyaltySettings(true, 100, 100, 0), default)
        );
        Assert.Equal("FORBIDDEN", refused.Code);
        Assert.Equal(
            "0",
            await database.OneAsync(
                "SELECT count(*) FROM audit_log WHERE command IN ('customer.limit.set','customer.archive','customer.unarchive','loyalty.settings.set')"
            )
        );
    }

    [Fact]
    public async Task Read_only_subscription_does_not_issue_new_guest_statement_links()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var session = await register.SignInAsync(shop, database, "Yaw Boateng", "1357");
        var context = new CommandContext(register.Scope.OrgId, "test") { ActorId = session.UserId };
        await database.RunAsync(
            $"INSERT INTO subscription(org_id,billing_day,next_invoice_on,status) VALUES ('{register.Scope.OrgId}',1,current_date+1,'read_only')"
        );
        var customer = Guid.Parse(await database.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'"));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var refused = await Assert.ThrowsAsync<RuleException>(() =>
            new Statements(shop.Commands, new string('s', 32)).IssueAsync(
                context,
                customer,
                new StatementPeriod(today.AddDays(-30), today),
                default
            )
        );
        Assert.Equal("FORBIDDEN", refused.Code);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM statement_link"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Customer_payment_collection_continues_when_read_only_or_branch_restricted(bool readOnly)
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var session = await register.SignInAsync(shop, database, "Yaw Boateng", "1357");
        var context = new CommandContext(register.Scope.OrgId, "test")
        {
            ActorId = session.UserId,
            BranchId = register.Scope.BranchId,
        };
        if (readOnly)
            await database.RunAsync(
                $"INSERT INTO subscription(org_id,billing_day,next_invoice_on,status) VALUES ('{register.Scope.OrgId}',1,current_date+1,'read_only')"
            );
        if (!readOnly)
            await database.RunAsync(
                $"INSERT INTO member_branch(org_id,member_id,branch_id) SELECT org_id,id,'{register.Scope.BranchId}' FROM member WHERE user_id='{session.UserId}'"
            );
        var customer = Guid.Parse(await database.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'"));
        await database.RunAsync(
            $"INSERT INTO credit_entry(org_id,customer_id,kind,amount,reason,occurred_at) VALUES ('{register.Scope.OrgId}','{customer}','transfer',300000,'test opening',now())"
        );
        await new AccountPayments(shop.Commands).RecordAsync(
            context,
            Guid.CreateVersion7(),
            customer,
            "cash",
            100000,
            null,
            default
        );
        Assert.Equal("200000", await database.OneAsync($"SELECT sum(amount) FROM credit_entry WHERE customer_id='{customer}'"));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
    }
}
