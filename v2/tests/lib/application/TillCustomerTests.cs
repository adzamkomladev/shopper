using Shopper.Application.Customers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>Customers added and edited on a till that may have been offline, and may send everything twice.</summary>
public sealed class TillCustomerTests : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private Shop _shop = null!;
    private TillCustomers _till = null!;
    private Guid _id;

    public async ValueTask InitializeAsync()
    {
        _shop = new Shop(await Database.CreateAsync(Accounts.Dump));
        await _shop.Database.RunAsync(
            "UPDATE cashier_session SET issued_at = now() - interval '2 hours', expires_at = now() + interval '2 hours'"
        );
        _till = new TillCustomers(_shop.Commands);
        _id = Guid.CreateVersion7();
    }

    public ValueTask DisposeAsync() => _shop.Database.DisposeAsync();

    private Task<AcceptedCustomer> SendAsync(CustomerChange change, string type, Guid? request = null) =>
        _till.AcceptAsync(
            Accounts.Register,
            new CustomerEvent(CustomerEvent.Version, type, change),
            Accounts.Proof,
            request ?? Guid.CreateVersion7(),
            "test",
            Ct
        );

    private CustomerChange New(string name = "Adwoa Mensah", string phone = "+233 24 123 4567") =>
        new(Accounts.Register.OrgId, Accounts.SessionId, DateTimeOffset.UtcNow, _id, name, phone, CustomerKinds.Individual);

    private CustomerChange Edit(int version, DateTimeOffset at, params (string Field, string? Value)[] changes) =>
        new(
            Accounts.Register.OrgId,
            Accounts.SessionId,
            at,
            _id,
            BaseVersion: version,
            Changes: changes.ToDictionary(c => c.Field, c => c.Value)
        );

    [Fact]
    public async Task A_customer_sent_twice_is_added_once()
    {
        var first = await SendAsync(New(), CustomerEvent.Created);
        var again = await SendAsync(New(), CustomerEvent.Created);
        Assert.Equal((1, 1), (first.Version, again.Version));
        Assert.Equal("0241234567", first.Customer.Phone);
        Assert.Equal(["1"], await _shop.Database.RowsAsync($"SELECT count(*)::text FROM customer WHERE id = '{_id}'"));
        Assert.Single(_shop.Outbox.Changes, c => c.Topic == Topics.Customers);
        await Refused("CONFLICT", () => SendAsync(New("Someone Else"), CustomerEvent.Created));
    }

    /// <summary>The box counts what each till sent, so a customer it already had is noted once for this till.</summary>
    [Theory]
    [InlineData("customer.till.create", false, 1)]
    [InlineData("customer.sale.create", false, 1)]
    [InlineData("customer.sale.create", true, 0)]
    public async Task A_customer_the_box_already_had_is_noted_once_for_each_till(string command, bool sameTill, int noted)
    {
        await SendAsync(New(), CustomerEvent.Created);
        var device = sameTill ? "device_id" : "NULL";
        await _shop.Database.RunAsync(
            $"""
            ALTER TABLE audit_log DISABLE TRIGGER audit_log_append_only;
            UPDATE audit_log SET command = '{command}', device_id = {device} WHERE entity_id = '{_id}';
            """
        );
        await SendAsync(New(), CustomerEvent.Created);
        await SendAsync(New(), CustomerEvent.Created);
        var mine = $"""
            SELECT count(*)::text FROM audit_log WHERE entity_id = '{_id}' AND command = 'customer.till.create'
              AND device_id = '{Accounts.Register.DeviceId}'
            """;
        Assert.Equal([$"{noted}"], await _shop.Database.RowsAsync(mine));
        Assert.Single(_shop.Outbox.Changes, c => c.Topic == Topics.Customers);
    }

    [Fact]
    public async Task The_later_change_of_each_field_wins_whichever_arrives_first()
    {
        var now = DateTimeOffset.UtcNow;
        await SendAsync(New(), CustomerEvent.Created);
        // The office renames them half an hour ago; the till, offline, had renamed them an hour ago and changed the phone.
        await SendAsync(Edit(1, now.AddMinutes(-30), ("name", "Adwoa Office")), CustomerEvent.Updated);
        var merged = await SendAsync(
            Edit(1, now.AddMinutes(-60), ("name", "Adwoa Till"), ("phone", "0209876543")),
            CustomerEvent.Updated
        );
        Assert.Equal(("Adwoa Office", "0209876543", 3), (merged.Customer.Name, merged.Customer.Phone, merged.Version));
        // A till edit made after the office's is kept, though it was based on the first version too.
        var later = await SendAsync(Edit(1, now.AddMinutes(-10), ("name", "Adwoa Last")), CustomerEvent.Updated);
        Assert.Equal("Adwoa Last", later.Customer.Name);
    }

    /// <summary>The newest edit found its value there already. It still wins over an older one that comes in after it.</summary>
    [Fact]
    public async Task The_newest_edit_wins_also_when_it_changed_nothing()
    {
        var now = DateTimeOffset.UtcNow;
        await SendAsync(New(), CustomerEvent.Created);
        await SendAsync(Edit(1, now.AddMinutes(-50), ("name", "Adwoa B")), CustomerEvent.Updated);
        await SendAsync(Edit(1, now.AddMinutes(-10), ("name", "Adwoa B")), CustomerEvent.Updated);
        var last = await SendAsync(Edit(1, now.AddMinutes(-30), ("name", "Adwoa C")), CustomerEvent.Updated);
        Assert.Equal("Adwoa B", last.Customer.Name);
    }

    /// <summary>The log keeps the last four digits alone, so both numbers read the same there.</summary>
    [Fact]
    public async Task A_newer_phone_number_is_kept_even_when_its_last_digits_are_the_same()
    {
        var now = DateTimeOffset.UtcNow;
        await SendAsync(New(), CustomerEvent.Created);
        await SendAsync(Edit(1, now.AddMinutes(-30), ("phone", "0501114567")), CustomerEvent.Updated);
        var merged = await SendAsync(Edit(1, now.AddMinutes(-60), ("phone", "0209876543")), CustomerEvent.Updated);
        Assert.Equal("0501114567", merged.Customer.Phone);
    }

    [Fact]
    public void A_phone_number_is_written_in_plain_digits() => Assert.Null(CustomerFields.NormalPhone("0٢٤١٢٣٤٥٦٧"));

    [Fact]
    public async Task An_edit_sent_twice_changes_the_customer_once()
    {
        await SendAsync(New(), CustomerEvent.Created);
        var (edit, request) = (Edit(1, DateTimeOffset.UtcNow, ("name", "Adwoa New")), Guid.CreateVersion7());
        await SendAsync(edit, CustomerEvent.Updated, request);
        Assert.Equal(2, (await SendAsync(edit, CustomerEvent.Updated, request)).Version);
    }

    [Theory]
    [InlineData("name", "")]
    [InlineData("phone", "12")]
    [InlineData("kind", "robot")]
    [InlineData("creditLimit", "5")]
    [InlineData("name", null)]
    public async Task An_edit_that_makes_no_sense_is_refused(string field, string? value)
    {
        await SendAsync(New(), CustomerEvent.Created);
        await Assert.ThrowsAsync<RuleException>(() =>
            SendAsync(Edit(1, DateTimeOffset.UtcNow, (field, value)), CustomerEvent.Updated)
        );
    }

    [Fact]
    public async Task Nobody_adds_customers_without_the_permission_or_the_sessions_proof()
    {
        await Assert.ThrowsAsync<RuleException>(() =>
            _till.AcceptAsync(
                Accounts.Register,
                new CustomerEvent(CustomerEvent.Version, CustomerEvent.Created, New()),
                "not the proof",
                Guid.CreateVersion7(),
                "test",
                Ct
            )
        );
        // A session keeps the permissions it was opened with, so an offline till and the server agree on it.
        await _shop.Database.RunAsync("UPDATE cashier_session SET permissions = permissions - 'customer.write'");
        await Refused("PERMISSION_DENIED", () => SendAsync(New(), CustomerEvent.Created));
    }

    [Fact]
    public async Task An_archived_customer_is_not_edited_from_a_till()
    {
        await SendAsync(New(), CustomerEvent.Created);
        var office = new CommandContext(Accounts.Register.OrgId, "test") { ActorId = Accounts.CashierId };
        var customers = new CustomerCommands(_shop.Commands);
        Assert.True(await customers.ArchiveAsync(office, _id, Ct));
        await Refused("ARCHIVED", () => SendAsync(Edit(1, DateTimeOffset.UtcNow, ("name", "Late")), CustomerEvent.Updated));
        await customers.RestoreAsync(office, _id, Ct);
        await SendAsync(Edit(1, DateTimeOffset.UtcNow, ("name", "Late")), CustomerEvent.Updated);
    }

    private static async Task Refused(string code, Func<Task> act) =>
        Assert.Equal(code, (await Assert.ThrowsAsync<RuleException>(act)).Code);
}
