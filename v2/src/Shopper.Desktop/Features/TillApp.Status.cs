using Shopper.Desktop.Devices;
using Shopper.Desktop.Printing;

namespace Shopper.Desktop.Features;

public sealed partial class TillApp
{
    private bool _status;

    [Command]
    private void ToggleStatus() => _status = !_status;

    private void RegisterStatus()
    {
        if (!_status)
            return;
        var till = _till!;
        var status = till.Status;
        var devices = till.Devices;
        using (Dialog().Width(500).Pad(24).Gap(14).OnDismiss(ToggleStatusCommand))
        {
            DialogTitle("Register status");
            Text(till.Register.RegisterName).Heading().Bold();
            Text(Server(status.Server)).Bold();
            if (status.Problem is { } problem)
                Text(problem).Small();
            Hint("Waiting to send", status.Pending.ToString());
            Hint("Refused by the server", status.Blocked.ToString());
            Divider();
            Hint(
                "Last print",
                till.Printing.Last?.Outcome switch
                {
                    PrintOutcome.Failed => "Failed · check the printer",
                    PrintOutcome.Printing => "Printing",
                    PrintOutcome.Printed => "Sent",
                    _ => "Nothing sent this session",
                }
            );
            Hint("Serial scanner", Describe(devices.Scanner));
            Hint("Scale", Describe(devices.Scale));
            Hint("Pole display", Describe(devices.Display.State));
            if (devices.CustomerScreen)
                Hint("Customer screen", _customerWindow is { IsOpen: true } ? "Connected" : "Disconnected");
            using (Row().Gap(12))
            {
                Button("Sync now", SyncCommand).MinHeight(48).Share().Tooltip("F8");
                Button("Close", ToggleStatusCommand, ButtonKind.Primary).MinHeight(48).Share().Tooltip("Esc");
            }
        }
    }

    private static string Describe(DeviceState state) =>
        state switch
        {
            DeviceState.Connected => "Connected",
            DeviceState.Connecting => "Connecting…",
            DeviceState.Lost => "Disconnected",
            _ => "Not set up",
        };
}
