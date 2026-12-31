using Shopper.Application.Customers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> CustomersAsync(CancellationToken ct)
    {
        var mayEdit = May("customer.write");
        var manage = Wide("customer.manage");
        var rows = await Db.QueryAsync(
            $"""
            SELECT c.id,c.name,c.phone,c.kind,c.xmin::text,c.business_name,
              coalesce((SELECT sum(amount) FROM credit_entry WHERE org_id=c.org_id AND customer_id=c.id),0)::bigint,
              c.credit_limit, c.kyc_verified_at IS NOT NULL,
              coalesce((SELECT sum(points) FROM loyalty_entry WHERE org_id=c.org_id AND customer_id=c.id),0)::bigint, c.archived_at IS NOT NULL
            FROM customer c WHERE c.org_id={Org} AND ({manage} OR c.archived_at IS NULL) AND c.merged_into_id IS NULL
              AND ({Target}::text IS NULL OR c.id::text={Target})
              AND (c.name ILIKE {Pattern} OR c.phone ILIKE {Pattern} OR c.business_name ILIKE {Pattern})
            ORDER BY c.archived_at IS NOT NULL,c.updated_at DESC,c.id DESC LIMIT {Limit} OFFSET {Offset}
            """,
            r =>
            {
                if (r.GetBoolean(10))
                    return new DeskRow(
                        r.GetGuid(0).ToString(),
                        r.GetString(1),
                        r.GetString(2),
                        "Archived",
                        r.GetString(4),
                        [new("restore", "Bring back", [], true)]
                    );
                var actions = new List<DeskAction>();
                if (mayEdit)
                    actions.Add(new("edit", "Edit customer", Fields(r.GetString(1), r.GetString(2))));
                var detail = $"{r.GetString(2)} · {r.Text(5) ?? r.GetString(3)}";
                if (manage)
                {
                    detail += $" · {r.GetInt64(9)} points · Limit {Money.Format(r.GetInt64(7))}";
                    if (IdentityReady && Branches.Length == 0)
                        actions.Add(
                            new(
                                "verify-credit",
                                "Start credit check",
                                [new("limit", "Requested credit limit", Kind: "money")],
                                true
                            )
                        );
                    if (r.GetBoolean(8))
                        actions.Add(
                            new(
                                "limit",
                                "Change credit limit",
                                [new("amount", "Credit limit", Money.ToInput(r.GetInt64(7)), "money")],
                                true
                            )
                        );
                    actions.Add(new("archive", "Archive customer", [], true));
                    actions.Add(
                        new(
                            "merge",
                            "Merge into another customer",
                            [new("phone", "Phone of customer to keep"), new("name", "Exact name of customer to keep")],
                            true
                        )
                    );
                }
                return new DeskRow(
                    r.GetGuid(0).ToString(),
                    r.GetString(1),
                    detail,
                    manage ? $"Balance {Money.Format(r.GetInt64(6))}" : "",
                    r.GetString(4),
                    [.. actions]
                );
            },
            ct
        );
        return new(
            "A negative balance is a deposit. Merging moves the balance and points to the customer you name and retires the duplicate.",
            mayEdit ? [new("add", "Add customer", Fields("", ""))] : [],
            rows
        );

        static DeskField[] Fields(string name, string phone) =>
            [new("name", "Customer name", name), new("phone", "Phone", phone)];
    }

    private async Task CustomerAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var v = edit.Values;
        if (edit.Action == "add")
        {
            var fields = new CustomerFields(v["name"], v["phone"], CustomerKinds.Individual, null, null).Checked();
            await CustomerCommands.CreateAsync(scope, edit.RequestId, fields, ct);
            return;
        }
        var id = Guid.Parse(edit.Id);
        if (edit.Action is "archive" or "restore")
        {
            await CustomerCommands.SetArchivedAsync(scope, id, edit.Action == "archive", ct);
            return;
        }
        if (edit.Action == "merge")
        {
            await CustomerMerge.ApplyAsync(scope, id, v["phone"], v["name"], ct);
            return;
        }
        if (edit.Action == "limit")
        {
            var changedLimit = await CreditLimits.ApplyAsync(scope, id, Amount(v["amount"]), false, ct);
            await scope.AuditAsync("customer.limit.set", changedLimit.Audit!, ct);
            return;
        }
        var current = await CustomerReader.RequireAsync(Db, Org, id, true, ct);
        var changed = (current.Fields with { Name = v["name"], Phone = v["phone"] }).Checked();
        await CustomerCommands.WriteAsync(scope, current, changed, ct);
    }
}
