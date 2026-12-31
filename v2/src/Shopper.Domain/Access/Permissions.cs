namespace Shopper.Domain.Access;

/// <summary>Permission codes both the server and the till check. What a role may do is data (role_permission); a role name never decides.</summary>
public static class Permissions
{
    public const string ReadProducts = "product.read";
    public const string WriteProducts = "product.write";
    public const string ReadStock = "stock.read";
    public const string WriteStock = "stock.write";
    public const string Sell = "sale.create";
    public const string Discount = "sale.discount";
    public const string OverridePrice = "sale.price_override";
    public const string EnrollDevice = "device.enroll";
    public const string OpenShift = "shift.write";
    public const string ReadShifts = "shift.read";
    public const string ApproveShift = "shift.approve";
    public const string ReadReports = "report.read";
    public const string ReadCustomers = "customer.read";
    public const string WriteCustomers = "customer.write";
    public const string ManageCustomers = "customer.manage";
    public const string ApproveIdentity = "kyc.approve";
    public const string ShopSettings = "register.settings";
    public const string TakeMomo = "payment.momo";
    public const string Reconcile = "payment.reconcile";
    public const string RequestRefund = "refund.request";
    public const string ApproveRefund = "refund.approve";

    /// <summary>What somebody else may allow on a till by typing their PIN there.</summary>
    public static readonly string[] Approvals = [ApproveRefund, "sale.void", OverridePrice, ApproveShift, "staff.unlock"];
}
