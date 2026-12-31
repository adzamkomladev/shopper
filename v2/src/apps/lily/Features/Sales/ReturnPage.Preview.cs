using Shopper.Domain;
using Shopper.Domain.Refunds;

namespace Shopper.Desktop.Features.Sales;

/// <summary>What the return would pay back, worked out again with every change.</summary>
public sealed partial class ReturnPage
{
    private RefundSnapshot? _preview;
    private string? _previewProblem;

    /// <summary>Counts the previews asked for.</summary>
    private int _previews;

    private async Task PreviewAsync()
    {
        _pin.SetText("");
        _slip.SetText("");
        _pinProblem = _slipProblem = null;
        (_preview, _previewProblem) = (null, null);
        var asked = ++_previews;
        (RefundSnapshot? Refund, string? Problem) answer = default;
        if (Taking is { Count: > 0 } taking)
            try
            {
                answer.Refund = await till.Returns.PreviewAsync(cashier, found, taking, _method);
            }
            catch (RuleException refused)
            {
                answer.Problem = refused.Message;
            }
        // Only the last one asked for is about what the page shows now.
        if (asked == _previews)
            (_preview, _previewProblem) = answer;
        Invalidate();
    }
}
