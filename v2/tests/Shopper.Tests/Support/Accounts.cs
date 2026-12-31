using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Application.Registers;
using Shopper.Domain.Sales;

namespace Shopper.Tests.Support;

/// <summary>
/// A second recording of v1: a business buying on account and with points, a walk-in customer first heard of from a sale,
/// an account payment, and refunds of each. The database is the shop just before the first of them.
/// </summary>
public static class Accounts
{
    public const string Dump = "accounts.sql.gz";
    public static readonly JsonNode Data = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden.Folder, "accounts.json")))!;

    public static readonly Guid Business = Guid.Parse(Data["customers"]!["business"]!["id"]!.GetValue<string>());
    public static readonly Guid WalkIn = Guid.Parse(Data["customers"]!["walkIn"]!["id"]!.GetValue<string>());
    public static readonly Guid SessionId = Guid.Parse(Data["session"]!["id"]!.GetValue<string>());
    public static readonly string Proof = Data["session"]!["proof"]!.GetValue<string>();

    public static RegisterScope Register { get; } = new(Id("orgId"), Id("deviceId"), Id("branchId"), Id("storeId"));

    public static Guid CashierId => Id("cashierId");

    public static IEnumerable<SaleEvent> Sales => Data["sales"]!.AsArray().Select(s => SaleEvents.Decode(Element(s)));

    public static IEnumerable<JsonElement> Refunds => Data["refunds"]!.AsArray().Select(r => Element(r!["event"]));

    public static JsonElement Element(JsonNode? node) => node.Deserialize<JsonElement>();

    /// <summary>The rows v1 left for one kind of record.</summary>
    public static List<string> Expected(string name) => [.. Data["rows"]![name]!.AsArray().Select(r => r!.GetValue<string>())];

    public static Task<List<string>> ActualAsync(Database database, string name) =>
        database.RowsAsync(Data["queries"]![name]!.GetValue<string>());

    private static Guid Id(string name) => Guid.Parse(Data["identity"]![name]!.GetValue<string>());
}
