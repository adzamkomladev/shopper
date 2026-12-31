using Shopper.Desktop.Devices;

namespace Shopper.Desktop.Features.Selling;

/// <summary>A scanner on a serial port, the scale, and what the customer is shown.</summary>
public sealed partial class CounterPage
{
    public void DevicesChanged() => Invalidate();

    /// <summary>Shows the customer what the cashier sees of this sale: its goods, or its total once it is paid.</summary>
    public void Face() => face(_finished is { } receipt ? CustomerView.Of(receipt) : CustomerView.Of(_basket));

    /// <summary>A code from the serial scanner. False while something else has to be answered first.</summary>
    public bool Scanned(string code)
    {
        if (_over is not null || _naming || _emptying)
            return false;
        if (_finished is not null)
            Scan();
        _ = ChangeAsync(() => till.Counter.ScanAsync(cashier, code));
        return true;
    }

    /// <summary>The scale beside the basket, and a scanner that stopped answering.</summary>
    private void Plugged()
    {
        var devices = till.Devices;
        if (devices.Scanner == DeviceState.Lost)
        {
            Divider();
            using (Row(role: Role.Status).MinHeight(44).PadX(24).ItemsCenter().KeepSize())
                Text("The scanner is not connected. Check its cable, or type the code.").Small().TextColor(Colors.Error).Wrap();
        }
        if (devices.Display.State == DeviceState.Lost)
            using (Row(role: Role.Status).MinHeight(44).PadX(24).ItemsCenter().KeepSize())
                Text("The customer display is disconnected. Check its cable.").Small().TextColor(Colors.Error).Wrap();
        if (devices.Scale == DeviceState.None)
            return;
        Divider();
        using (Row(role: Role.Group, label: "Scale").MinHeight(56).PadX(24).PadY(6).Gap(12).ItemsCenter().KeepSize())
        {
            var weight = devices.Weight;
            if (weight is { State: ScaleState.Steady or ScaleState.Moving })
                Text($"{Domain.Quantity.Format((weight.Milligrams + 500) / 1_000)} kg").FontSize(18).Bold().MinWidth(96);
            Text(Said(devices.Scale, weight)).Small().Muted();
            Spacer();
            Button("Use weight · F9", WeighCommand)
                .MinHeight(44)
                .Tooltip("F9")
                .Focusable(false)
                .Disabled(Weighed is not { } line || weight?.In(line.Unit) is null);
        }
    }

    private static string Said(DeviceState scale, ScaleReading? weight) =>
        scale switch
        {
            DeviceState.Lost => "The scale is not connected",
            DeviceState.Connecting => "Looking for the scale…",
            _ => weight?.State switch
            {
                ScaleState.Steady => "Steady",
                ScaleState.Moving => "Still moving",
                ScaleState.Empty => "Nothing on the scale",
                ScaleState.BelowZero => "Below zero. Empty the scale and zero it.",
                ScaleState.Overloaded => "Too heavy for this scale",
                _ => "The scale says nothing",
            },
        };

    /// <summary>The chosen line, when it is sold by weight.</summary>
    private (Guid Id, string Unit)? Weighed =>
        Selected is { Line.BaseUnit: "kg" or "g" } line ? (line.Draft.Id, line.Line.BaseUnit) : null;

    /// <summary>Puts what is on the scale on the chosen line. Only a steady weight, said just now, is ever charged for.</summary>
    [Command]
    private async void Weigh()
    {
        if (_finished is not null || till.Devices.Scale == DeviceState.None)
            return;
        if (Weighed is not { } line)
            Problem = "Choose goods sold by weight, then weigh them.";
        else if (till.Devices.Weight?.In(line.Unit) is not { } amount)
            Problem = "Wait until the weight is steady.";
        else
        {
            if (_editing is not null)
                LeaveQuantity();
            await ChangeAsync(() => till.Counter.SetQuantityAsync(cashier, line.Id, amount));
        }
    }
}
