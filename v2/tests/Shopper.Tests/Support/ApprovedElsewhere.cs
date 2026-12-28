using Shopper.Application.Registers;

namespace Shopper.Tests.Support;

/// <summary>A manager's answer to a request a v1 till sent, as v1 keeps it.</summary>
public static class ApprovedElsewhere
{
    public static async Task<Guid> AddAsync(
        Database database,
        RegisterScope register,
        Guid manager,
        string kind,
        long amount,
        Guid? saleId = null
    )
    {
        var id = Guid.CreateVersion7();
        var sale = saleId is null ? "null" : $"\"{saleId}\"";
        await database.RunAsync(
            $$"""
            INSERT INTO approval_request (id, org_id, branch_id, device_id, requested_by, kind, subject, status, decided_by, decided_at, expires_at)
            VALUES ('{{id}}', '{{register.OrgId}}', '{{register.BranchId}}', '{{register.DeviceId}}', '{{manager}}', '{{kind}}',
              '{"saleId":{{sale}},"amount":{{amount}}}', 'approved', '{{manager}}', now(), now())
            """
        );
        return id;
    }
}
