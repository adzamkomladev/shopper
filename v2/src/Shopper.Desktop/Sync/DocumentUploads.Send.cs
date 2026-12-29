using System.Text.Json;
using Shopper.Contracts;

namespace Shopper.Desktop.Sync;

internal sealed partial class DocumentUploads
{
    private async Task<(string?, Rejection?)> SendStockAsync(WaitingDocument document, CancellationToken ct)
    {
        using var stock = JsonDocument.Parse(document.Payload);
        var reply = await client.SendStockAsync(new(document.Id, document.Proof, stock.RootElement, document.Again), ct);
        if (document.Again && reply.Rejected is { Code: "INVALID_SESSION" } rejection)
            return (
                null,
                rejection with
                {
                    Message =
                        "The restored box could not verify this sign-in. Nothing was applied. Enter the delivery again or recount every item.",
                }
            );
        return (
            reply.Accepted is null ? null : JsonSerializer.Serialize(reply.Accepted, ContractsJson.Default.AcceptedStock),
            reply.Rejected
        );
    }

    private async Task<(string?, Rejection?)> SendCustomerAsync(WaitingDocument document, CancellationToken ct)
    {
        var change = JsonSerializer.Deserialize(document.Payload, ContractsJson.Default.CustomerEvent)!;
        var reply = await client.SendCustomerAsync(new(document.Id, document.Proof, change), ct);
        return (
            reply.Accepted is null ? null : JsonSerializer.Serialize(reply, ContractsJson.Default.CustomerReply),
            reply.Rejected
        );
    }

    private async Task<(string?, Rejection?)> SendPaymentAsync(WaitingDocument document, CancellationToken ct)
    {
        var payment = JsonSerializer.Deserialize(document.Payload, ContractsJson.Default.AccountPaymentEvent)!;
        var reply = await client.SendAccountPaymentAsync(new(document.Id, document.Proof, payment), ct);
        return (JsonSerializer.Serialize(reply, ContractsJson.Default.AccountPaymentReply), reply.Rejected);
    }

    private async Task<(string?, Rejection?)> SendRefundAsync(WaitingDocument document, CancellationToken ct)
    {
        using var refund = JsonDocument.Parse(document.Payload);
        var reply = await client.SendRefundAsync(new(document.Id, document.Proof, refund.RootElement, document.Again), ct);
        return (JsonSerializer.Serialize(reply, ContractsJson.Default.RefundReply), reply.Rejected);
    }
}
