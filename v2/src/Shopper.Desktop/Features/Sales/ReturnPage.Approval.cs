using Shopper.Desktop.Registers;
using Shopper.Domain.Access;

namespace Shopper.Desktop.Features.Sales;

/// <summary>The manager who allows a return, by their own PIN.</summary>
public sealed partial class ReturnPage
{
    private void Approval()
    {
        using (Column(role: Role.Group, label: "Manager’s approval").Pad(16).Gap(12).Fill(Colors.Well).Radius(8))
        {
            Text("A manager has to allow this return.").Bold().Wrap();
            if (_managers.Count == 0)
            {
                Text("This till does not know any manager’s PIN yet. Connect it to the shop’s server once.").Small().Wrap();
                return;
            }
            using (RadioGroup(label: "Manager").Gap(4))
                foreach (var manager in _managers)
                    Radio(manager.Name, manager.Id == _manager, WhoCommand(manager), id: manager.Id).MinHeight(44).ItemsCenter();
            using (Field("Their PIN", _pinProblem, id: "pin"))
                PasswordField(_pin, "").FillWidth().MinHeight(48).FontSize(20).OnKey(Keys.Enter, RefundCommand);
            Keypad(decimals: false, height: 44);
        }
    }

    [Command]
    private void Who(Manager manager)
    {
        _manager = manager.Id;
        _pin.SetText("");
        Focus("pin");
    }
}
