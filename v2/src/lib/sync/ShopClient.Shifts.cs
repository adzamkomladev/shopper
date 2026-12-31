using Shopper.Contracts;

namespace Shopper.Sync;

public sealed partial class ShopClient
{
    public async Task<ShiftReply> SendShiftAsync(ShiftUpload upload, CancellationToken ct = default)
    {
        var (sends, answers) = (ContractsJson.Default.ShiftUpload, ContractsJson.Default.ShiftReply);
        var reply = await UploadAsync("/api/sync/shifts", upload, sends, answers, ct);
        return Decided(reply, upload.RequestId, reply.RequestId, reply.Accepted, reply.Rejected);
    }
}
