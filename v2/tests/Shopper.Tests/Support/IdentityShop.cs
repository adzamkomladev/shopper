using Shopper.Application.Workflows;
using Shopper.Persistence.Commands;

namespace Shopper.Tests.Support;

/// <summary>A shop with invitations, signups and cases as v1 leaves them, and the real worker that waits on them.</summary>
public sealed class IdentityShop : IAsyncDisposable
{
    private readonly FakePaystack _paystack = new();

    public Database Database { get; private init; } = null!;
    public MomoWorker Worker { get; private set; } = null!;
    public Guid Org { get; } = Accounts.Register.OrgId;
    public CommandContext Context => new(Org, "test");

    public static async Task<IdentityShop> OpenAsync()
    {
        var shop = new IdentityShop { Database = await Database.CreateAsync(Accounts.Dump) };
        shop.Worker = await MomoWorker.StartAsync(shop.Database, shop._paystack);
        return shop;
    }

    /// <summary>Stops the box, lets the test change what it slept through, and starts it again.</summary>
    public async Task RestartAsync(Func<Task> meanwhile)
    {
        await Worker.DisposeAsync();
        await meanwhile();
        Worker = await MomoWorker.StartAsync(Database, _paystack);
    }

    public Task StartAsync<T>(Guid id, CommandContext? context = null)
        where T : CaseFlow => Worker.Get<T>().StartAsync(context ?? Context, id, default);

    public Task<bool> WakeAsync<T>(Guid id, CommandContext? context = null)
        where T : CaseFlow => Worker.Get<T>().WakeAsync(context ?? Context, id, default);

    public async Task<Guid> InviteAsync(string expires)
    {
        var id = Guid.CreateVersion7();
        await Database.RunAsync(
            $"""
            INSERT INTO invitation (id, org_id, organization_id, email, expires_at, inviter_id)
            SELECT '{id}', '{Org}', '{Org}', 'ama@shop.test', now() + interval '{expires}', id FROM "user"
            WHERE org_id = '{Org}' LIMIT 1
            """
        );
        return id;
    }

    public async Task<Guid> SignUpAsync(string expires, Guid? id = null, string offer = "cloud")
    {
        var request = id ?? Guid.CreateVersion7();
        await Database.RunAsync(
            $"""
            INSERT INTO registration_request (id, email, name, shop_name, shop_code, expires_at, offer)
            VALUES ('{request}', 'kofi@shop.test', 'Kofi', 'New shop', 'new-shop', now() + interval '{expires}', '{offer}')
            """
        );
        return request;
    }

    public async Task<Guid> CreditCaseAsync(string status, string deadline)
    {
        var id = Guid.CreateVersion7();
        var column = status == "otp_sent" ? "otp_expires_at" : "decision_due_at";
        await Database.RunAsync(
            $"""
            INSERT INTO kyc_case (id, org_id, customer_id, purpose, requested_limit, phone, status, otp_digest, {column}, opened_by)
            SELECT '{id}', '{Org}', '{Accounts.Business}', 'credit', 1000000, '+233241234567', '{status}', 'digest',
              now() + interval '{deadline}', id FROM "user" WHERE org_id = '{Org}' LIMIT 1
            """
        );
        return id;
    }

    /// <summary>A submitted business case, its two certificates uploaded, whose first document lapses on the given day.</summary>
    public async Task SubmitBusinessAsync(string tin = "C0001234567", string expiresOn = "2099-01-01")
    {
        var (card, registration, tax) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        foreach (var asset in new[] { card, registration, tax })
            await Database.RunAsync(
                $"""
                INSERT INTO asset (id, org_id, purpose, visibility, bucket, key, file_name, content_type, size_bytes, sha256)
                VALUES ('{asset}', '{Org}', 'kyb_document', 'private', 'receipts', 'receipts/kyb/{asset}', 'scan.pdf',
                  'application/pdf', 10, repeat('a', 64))
                """
            );
        await Database.RunAsync(
            $$"""
            INSERT INTO kyb_case (org_id, status, version, business_name, registration_number, tin, settlement_bank,
              settlement_account, submitted_at, expires_on, directors, documents)
            VALUES ('{{Org}}', 'submitted', 1, 'Shop Ltd', 'CS1', '{{tin}}', '030100', '0123456789', now(), '{{expiresOn}}',
              '[{"name":"Ama","ghanaCard":"GHA-123456789-0","cardExpiresOn":"{{expiresOn}}","cardAssetId":"{{card}}"}]',
              '[{"kind":"registration_certificate","assetId":"{{registration}}","expiresOn":null},
                {"kind":"tin_certificate","assetId":"{{tax}}","expiresOn":null}]')
            ON CONFLICT (org_id) DO UPDATE SET status = 'submitted', version = kyb_case.version + 1, tin = excluded.tin,
              checks = '[]', decided_at = NULL, expires_on = excluded.expires_on
            """
        );
    }

    /// <summary>How often a command was audited in the shop's chain, or a signup's own.</summary>
    public async Task<int> AuditedAsync(string command, string table = "audit_log") =>
        int.Parse(await Database.OneAsync($"SELECT count(*) FROM {table} WHERE command = '{command}'"));

    public Task RunEndsAsync(string instance, string table = "workflow_run") =>
        Until.TrueAsync(async () =>
            (await Database.RowsAsync($"SELECT status FROM {table} WHERE instance_id = '{instance}'")) is ["completed"]
        );

    public Task WaitsAsync(string instance, string table = "workflow_run") =>
        Until.TrueAsync(async () =>
            await Database.OneAsync("SELECT count(*) FROM runwick.wf_runs") != "0"
            && (await Database.RowsAsync($"SELECT status FROM {table} WHERE instance_id = '{instance}'")) is ["waiting"]
        );

    public async ValueTask DisposeAsync()
    {
        await Worker.DisposeAsync();
        await Database.DisposeAsync();
        _paystack.Dispose();
    }
}
