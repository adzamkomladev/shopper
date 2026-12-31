using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Customers;

/// <param name="Pending">Added or changed here, and the server has not answered yet.</param>
/// <param name="Twin">Another record has the same name and phone.</param>
public sealed record LocalCustomer(Guid Id, CustomerFields Fields, int Version, bool Pending, bool Twin)
{
    /// <summary>What tells twins apart: the end of their reference. Everyone else needs nothing.</summary>
    public string? Mark => Twin ? $"No. {Id.ToString("N")[^4..].ToUpperInvariant()}" : null;

    public string Name => Fields.BusinessName ?? Fields.Name;

    internal SaleCustomer OnSale() => new(Id, Fields.Name, Fields.Phone, Fields.Kind, Fields.BusinessName, Fields.Tin);
}

/// <summary>The shop's customers as this till knows them: the server's, with this till's unanswered edits on top.</summary>
internal static class CustomerLookup
{
    private const int MostResults = 20;

    public static LocalCustomer? One(SqliteConnection db, Guid orgId, Guid id) =>
        db.First(
            $"""
            SELECT customer_id, name, phone, kind, business_name, tin, version, EXISTS (SELECT 1 FROM customer_upload u
              WHERE u.org_id = l.org_id AND u.customer_id = l.customer_id AND u.accepted_at IS NULL AND u.blocked_code IS NULL),
              EXISTS (SELECT 1 FROM customer_lookup t WHERE t.org_id = l.org_id AND t.phone = l.phone
                AND t.customer_id <> l.customer_id AND coalesce(t.business_name, t.name) = coalesce(l.business_name, l.name))
            FROM customer_lookup l WHERE org_id = {orgId} AND customer_id = {id}
            """,
            Read
        );

    /// <summary>By phone in any spelling, or by part of a name or number. The newest first.</summary>
    public static List<LocalCustomer> Search(SqliteConnection db, Guid orgId, string typed)
    {
        var text = typed.Trim();
        if (text.Length < 2)
            return [];
        var phone = CustomerFields.NormalPhone(text) ?? string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        return db.Query(
            $"""
            SELECT customer_id, name, phone, kind, business_name, tin, version, EXISTS (SELECT 1 FROM customer_upload u
              WHERE u.org_id = l.org_id AND u.customer_id = l.customer_id AND u.accepted_at IS NULL AND u.blocked_code IS NULL),
              EXISTS (SELECT 1 FROM customer_lookup t WHERE t.org_id = l.org_id AND t.phone = l.phone
                AND t.customer_id <> l.customer_id AND coalesce(t.business_name, t.name) = coalesce(l.business_name, l.name))
            FROM customer_lookup l WHERE org_id = {orgId}
              AND (instr(phone, {phone}) > 0 OR instr(lower(name), lower({text})) > 0
                OR instr(lower(coalesce(business_name, '')), lower({text})) > 0)
            ORDER BY phone = {phone} DESC,
              instr(' ' || lower(name) || ' ' || lower(coalesce(business_name, '')), ' ' || lower({text})) > 0 DESC,
              customer_id DESC LIMIT {MostResults}
            """,
            Read
        );
    }

    public static void Insert(SqliteConnection db, Guid orgId, Guid id, CustomerFields fields, int version) =>
        db.Execute(
            $"""
            INSERT INTO customer_lookup (org_id, customer_id, name, phone, kind, business_name, tin, version)
            VALUES ({orgId}, {id}, {fields.Name}, {fields.Phone}, {fields.Kind}, {fields.BusinessName}, {fields.Tin}, {version})
            ON CONFLICT (org_id, customer_id) DO UPDATE SET name = excluded.name, phone = excluded.phone, kind = excluded.kind,
              business_name = excluded.business_name, tin = excluded.tin, version = excluded.version
            WHERE excluded.version >= version
            """
        );

    /// <summary>What the server says about a customer, with the edits it has not seen yet put back on top.</summary>
    public static void Project(SqliteConnection db, Guid orgId, Customer customer)
    {
        if (customer.ArchivedAt is not null || customer.MergedIntoId is not null)
        {
            Remove(db, orgId, customer.Id);
            return;
        }
        Insert(db, orgId, customer.Id, customer.Fields, customer.Version);
        Replay(db, orgId, customer.Id);
    }

    public static void Remove(SqliteConnection db, Guid orgId, Guid id) =>
        db.Execute($"DELETE FROM customer_lookup WHERE org_id = {orgId} AND customer_id = {id}");

    /// <summary>Starts over from the whole list. Customers added here that the server has not heard of stay.</summary>
    public static void Replace(SqliteConnection db, Guid orgId, IReadOnlyList<Customer> customers)
    {
        db.Execute($"DELETE FROM customer_lookup WHERE org_id = {orgId}");
        foreach (var customer in customers)
            Insert(db, orgId, customer.Id, customer.Fields, customer.Version);
        var waiting = db.Query(
            $"""
            SELECT DISTINCT customer_id FROM customer_upload
            WHERE org_id = {orgId} AND accepted_at IS NULL AND blocked_code IS NULL
            """,
            r => r.Id(0)
        );
        foreach (var id in waiting)
            Replay(db, orgId, id);
    }

    private static void Replay(SqliteConnection db, Guid orgId, Guid id)
    {
        var waiting = db.Query(
            $"""
            SELECT payload FROM customer_upload WHERE org_id = {orgId} AND customer_id = {id}
              AND accepted_at IS NULL AND blocked_code IS NULL ORDER BY rowid
            """,
            r => JsonSerializer.Deserialize(r.GetString(0), ContractsJson.Default.CustomerEvent)!
        );
        foreach (var change in waiting.Select(e => e.Customer))
        {
            var known = One(db, orgId, id);
            if (change.Changes is null && known is null)
                Insert(db, orgId, id, new(change.Name!, change.Phone!, change.Kind!, change.BusinessName, change.Tin), 1);
            if (change.Changes is { } changes && known is not null)
                Insert(db, orgId, id, With(known.Fields, changes), known.Version);
        }
    }

    public static CustomerFields With(CustomerFields fields, Dictionary<string, string?> changes)
    {
        var all = JsonSerializer.SerializeToNode(fields, DomainJson.Default.CustomerFields)!.AsObject();
        foreach (var (field, value) in changes)
            all[field] = JsonValue.Create(value);
        return all.Deserialize(DomainJson.Default.CustomerFields)!;
    }

    private static LocalCustomer Read(SqliteDataReader r) =>
        new(
            r.Id(0),
            new CustomerFields(r.GetString(1), r.GetString(2), r.GetString(3), r.Text(4), r.Text(5)),
            r.GetInt32(6),
            r.GetBoolean(7),
            r.GetBoolean(8)
        );
}
