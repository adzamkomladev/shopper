using Shopper.Application.Payments;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>A payment from the request to its end, through the real workflow, against a Paystack that answers over HTTP.</summary>
public sealed class MomoTests : IAsyncLifetime
{
    private readonly FakePaystack _paystack = new();
    private Database _database = null!;
    private CommandContext _cashier = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(_database);
        var efua = Guid.Parse(await _database.OneAsync("SELECT id FROM \"user\" WHERE name LIKE 'Efua%'"));
        _cashier = register.Scope.Context("test") with { ActorId = efua, Role = "cashier" };
    }

    public async ValueTask DisposeAsync()
    {
        _paystack.Dispose();
        await _database.DisposeAsync();
    }

    private static MomoRequest Ask(Guid? reference = null) => new(125_000, "024 123 4567", "telecel", reference);

    [Fact]
    public async Task Approving_on_the_phone_confirms_the_payment_without_any_event_from_paystack()
    {
        _paystack.Say("/charge", "pay_offline");
        _paystack.Say("/transaction/verify/", "success");
        await using var worker = await MomoWorker.StartAsync(_database, _paystack, 0.3, 5);

        var asked = await worker.Payments.StartAsync(_cashier, Ask(), default);

        Assert.Equal(("pending", "******4567"), (asked.Status, asked.Phone));
        await UntilAsync(asked.Reference, MomoStatus.Confirmed);
        var charge = _paystack.Asked.Single(a => a.Path == "/charge").Body!;
        Assert.Equal(
            (1250, "GHS", "vod", asked.Reference),
            (
                (int)charge["amount"]!,
                (string)charge["currency"]!,
                (string)charge["mobile_money"]!["provider"]!,
                (string)charge["reference"]!
            )
        );
        // The number itself is nowhere in the shop's own records.
        Assert.Equal(
            "0",
            await _database.OneAsync(
                "SELECT (SELECT count(*) FROM payment WHERE payment::text LIKE '%241234567%') + (SELECT count(*) FROM audit_log WHERE payload::text LIKE '%241234567%')"
            )
        );
    }

    [Fact]
    public async Task Asking_twice_charges_once_and_another_amount_under_the_same_reference_is_refused()
    {
        _paystack.Say("/charge", "pay_offline");
        _paystack.Say("/transaction/verify/", "ongoing");
        await using var worker = await MomoWorker.StartAsync(_database, _paystack, 20);
        var reference = Guid.CreateVersion7();

        await worker.Payments.StartAsync(_cashier, Ask(reference), default);
        await worker.Payments.StartAsync(_cashier, Ask(reference), default);
        var refused = await Assert.ThrowsAsync<RuleException>(() =>
            worker.Payments.StartAsync(_cashier, Ask(reference) with { Amount = 1_000 }, default)
        );

        Assert.Equal("CONFLICT", refused.Code);
        await Until.TrueAsync(() => Task.FromResult(_paystack.Asked.Count == 1));
        await Task.Delay(300);
        Assert.Single(_paystack.Asked);
        Assert.Equal("1", await _database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'payment.momo.started'"));
    }

    [Fact]
    public async Task A_wrong_code_can_be_typed_again()
    {
        _paystack.Say("/charge", "send_otp");
        _paystack.Answers["/charge/submit_otp"] = () => (400, """{"status":false,"message":"Wrong code","code":"invalid_otp"}""");
        await using var worker = await MomoWorker.StartAsync(_database, _paystack, 20);
        var asked = await worker.Payments.StartAsync(_cashier, Ask(), default);
        await UntilAsync(asked.Reference, MomoStatus.Code);

        await worker.Payments.SubmitCodeAsync(_cashier, asked.Reference, "0000", default);
        await Until.TrueAsync(async () =>
            (await worker.Updates.ReadAsync(_cashier.OrgId, asked.Reference, default)).FailureReason == "Wrong code"
        );
        _paystack.Say("/charge/submit_otp", "success");
        await worker.Payments.SubmitCodeAsync(_cashier, asked.Reference, "4321", default);

        await UntilAsync(asked.Reference, MomoStatus.Confirmed);
        Assert.Equal("4321", (string)_paystack.Asked[^1].Body!["otp"]!);
        // The code opened someone's wallet, so the audit trail never holds it.
        Assert.Equal("0", await _database.OneAsync("SELECT count(*) FROM audit_log WHERE payload::text LIKE '%4321%'"));
    }

    [Fact]
    public async Task A_lost_answer_is_checked_and_never_taken_for_a_refusal()
    {
        _paystack.Answers["/charge"] = () => null;
        _paystack.Say("/transaction/verify/", "success");
        await using var worker = await MomoWorker.StartAsync(_database, _paystack, 0.3);

        var asked = await worker.Payments.StartAsync(_cashier, Ask(), default);

        await UntilAsync(asked.Reference, MomoStatus.Confirmed);
    }

    [Fact]
    public async Task A_success_for_another_amount_never_confirms_the_payment()
    {
        _paystack.Say("/charge", "success", pesewas: 100);
        _paystack.Say("/transaction/verify/", "success", pesewas: 100);
        await using var worker = await MomoWorker.StartAsync(_database, _paystack, 0.2, 0.4);

        var asked = await worker.Payments.StartAsync(_cashier, Ask(), default);

        await UntilAsync(asked.Reference, MomoStatus.Expired);
        await Until.TrueAsync(async () => await _database.OneAsync("SELECT current_step FROM workflow_run") == "late-check");
        Assert.Equal(MomoStatus.Expired, await _database.OneAsync("SELECT status FROM payment"));
    }

    [Fact]
    public async Task An_event_from_paystack_settles_the_payment_and_its_workflow()
    {
        _paystack.Say("/charge", "pay_offline");
        await using var worker = await MomoWorker.StartAsync(_database, _paystack, 20);
        var asked = await worker.Payments.StartAsync(_cashier, Ask(), default);
        await Until.TrueAsync(() => Task.FromResult(_paystack.Asked.Count == 1));

        await worker.Updates.ApplyAsync(
            new ProviderEvent("charge.success", asked.Reference, 125_000, Currency: "GHS"),
            "test",
            default
        );

        await Until.TrueAsync(async () => await _database.OneAsync("SELECT status FROM workflow_run") == "completed");
        Assert.Equal(MomoStatus.Confirmed, await _database.OneAsync("SELECT status FROM payment"));
    }

    [Fact]
    public async Task A_payer_who_approves_after_the_till_gave_up_is_still_found()
    {
        _paystack.Say("/charge", "pay_offline");
        _paystack.Say("/transaction/verify/", "ongoing");
        await using var worker = await MomoWorker.StartAsync(_database, _paystack, 0.2);
        var asked = await worker.Payments.StartAsync(_cashier, Ask(), default);
        await UntilAsync(asked.Reference, MomoStatus.Expired);

        _paystack.Say("/transaction/verify/", "success");

        await UntilAsync(asked.Reference, MomoStatus.Confirmed);
    }

    [Fact]
    public async Task A_refused_payment_says_why_and_a_failure_never_undoes_a_confirmation()
    {
        _paystack.Say("/charge", "failed", 400, ""","message":"Insufficient funds" """);
        await using var worker = await MomoWorker.StartAsync(_database, _paystack, 20);
        var asked = await worker.Payments.StartAsync(_cashier, Ask(), default);
        await UntilAsync(asked.Reference, MomoStatus.Failed);
        Assert.Equal(
            "Insufficient funds",
            (await worker.Updates.ReadAsync(_cashier.OrgId, asked.Reference, default)).FailureReason
        );

        await Apply("charge.success");
        await Apply("charge.success");
        await Apply("charge.failed");

        Assert.Equal(MomoStatus.Confirmed, (await worker.Updates.ReadAsync(_cashier.OrgId, asked.Reference, default)).Status);
        Assert.Equal("2", await _database.OneAsync("SELECT count(*) FROM payment_event"));
        var wrong = new ProviderEvent("charge.success", asked.Reference, 125_000, Currency: "USD");
        await Assert.ThrowsAsync<RuleException>(() => worker.Updates.ApplyAsync(wrong, "test", default));

        Task Apply(string kind) =>
            worker.Updates.ApplyAsync(new ProviderEvent(kind, asked.Reference, 125_000, Currency: "GHS"), "test", default);
    }

    private Task UntilAsync(string reference, string status) =>
        Until.TrueAsync(async () =>
            await _database.OneAsync($"SELECT status FROM payment WHERE reference = '{reference}'") == status
        );
}
