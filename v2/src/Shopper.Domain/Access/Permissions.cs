namespace Shopper.Domain.Access;

/// <summary>Permission codes both the server and the till check. What a role may do is data (role_permission); a role name never decides.</summary>
public static class Permissions
{
    public const string ReadProducts = "product.read";
    public const string WriteProducts = "product.write";
    public const string Sell = "sale.create";
    public const string Discount = "sale.discount";
    public const string OverridePrice = "sale.price_override";
    public const string EnrollDevice = "device.enroll";
    public const string OpenShift = "shift.write";
    public const string ReadReports = "report.read";
}
