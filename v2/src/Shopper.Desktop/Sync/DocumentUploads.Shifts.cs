using System.Text.Json;
using Shopper.Contracts;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Shifts;

namespace Shopper.Desktop.Sync;

internal sealed partial class DocumentUploads
{
    // An open or a counted shift has no report yet, and stays here.
    private static readonly Lane Shifts = new(
        new("shift"),
        "shift",
        "shift.upload.accept",
        "shift.upload.reject",
        "shift.upload.failed",
        new("d.status = 'closed'")
    )
    {
        Payload = new("report"),
        Session = new("closed_session_id"),
    };

    private async Task<(string?, Rejection?)> SendShiftAsync(WaitingDocument document, CancellationToken ct)
    {
        var session = await store.ReadAsync(db =>
            db.First($"SELECT closed_session_id FROM shift WHERE id = {document.Id}", r => r.Id(0))
        );
        var report = JsonSerializer.Deserialize(document.Payload, DomainJson.Default.ZReport)!;
        var closed = JsonSerializer.SerializeToElement(
            ShiftClosedEvent.Of(register.OrgId, session, report),
            DomainJson.Default.ShiftClosedEvent
        );
        var reply = await client.SendShiftAsync(new(document.Id, document.Proof, closed), ct);
        return (
            reply.Accepted is null ? null : JsonSerializer.Serialize(reply.Accepted, ContractsJson.Default.AcceptedShift),
            reply.Rejected
        );
    }
}
