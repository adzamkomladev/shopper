using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> RolesAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT r.id,r.name,r.protected_owner,r.xmin::text,
              ARRAY(SELECT p.code FROM permission p JOIN role_permission rp ON rp.org_id=p.org_id AND rp.permission_id=p.id
                WHERE rp.org_id=r.org_id AND rp.role_id=r.id ORDER BY p.code),
              EXISTS(SELECT FROM member WHERE org_id=r.org_id AND role_id=r.id AND user_id={Actor})
            FROM role r WHERE r.org_id={Org} AND r.archived_at IS NULL AND r.name ILIKE {Pattern}
              AND ({Target}::text IS NULL OR r.id::text={Target})
            ORDER BY r.name,r.id LIMIT {Limit} OFFSET {Offset}
            """,
            r =>
            {
                var codes = r.GetFieldValue<string[]>(4);
                var actions = new List<DeskAction>();
                if (May("role.write") && !r.GetBoolean(2) && codes.All(May))
                {
                    actions.Add(new("copy", "Copy role", [new("name", "Name for the new role")]));
                    if (!r.GetBoolean(5))
                    {
                        var add = Permissions.Except(codes).Order().Select(Option).ToArray();
                        if (add.Length > 0)
                            actions.Add(new("grant", "Grant access", [Choice("permission", "Permission", add)], true));
                        if (codes.Length > 0)
                            actions.Add(
                                new(
                                    "remove",
                                    "Remove access",
                                    [Choice("permission", "Permission", [.. codes.Select(Option)])],
                                    true
                                )
                            );
                    }
                }
                return new DeskRow(
                    r.GetGuid(0).ToString(),
                    r.GetString(1),
                    string.Join(", ", codes),
                    r.GetBoolean(2) ? "Protected" : $"{codes.Length} permissions",
                    r.GetString(3),
                    [.. actions]
                );
            },
            ct
        );
        return new(
            "Copy a role, adjust its permissions, then assign it in Staff. A change affects everyone with the role.",
            [],
            rows
        );
        static DeskOption Option(string code) => new(code, code.Replace('.', ' ').Replace('_', ' '));
    }

    private async Task RoleAsync(DeskEdit edit, CancellationToken ct)
    {
        var id = Guid.Parse(edit.Id);
        if (edit.Action == "copy")
        {
            await Db.ExecuteAsync($"INSERT INTO role(org_id,id,name) VALUES({Org},{edit.RequestId},{edit.Values["name"]})", ct);
            await Db.ExecuteAsync(
                $"""
                INSERT INTO role_permission(org_id,role_id,permission_id)
                SELECT org_id,{edit.RequestId},permission_id FROM role_permission WHERE org_id={Org} AND role_id={id}
                """,
                ct
            );
            return;
        }
        var code = edit.Values["permission"];
        if (edit.Action == "remove")
            await Db.ExecuteAsync(
                $"""
                DELETE FROM role_permission rp USING permission p WHERE rp.org_id={Org} AND rp.role_id={id}
                  AND p.org_id=rp.org_id AND p.id=rp.permission_id AND p.code={code}
                """,
                ct
            );
        else
            await Db.ExecuteAsync(
                $"""
                INSERT INTO role_permission(org_id,role_id,permission_id)
                SELECT org_id,{id},id FROM permission WHERE org_id={Org} AND code={code}
                """,
                ct
            );
        await Db.ExecuteAsync($"UPDATE role SET updated_at=now() WHERE org_id={Org} AND id={id}", ct);
    }

    private async Task<Section> DevicesAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT d.id,d.name,d.code,b.name,c.revoked_at IS NULL AND c.id IS NOT NULL,c.xmin::text,d.surface
            FROM device d JOIN branch b ON b.org_id=d.org_id AND b.id=d.branch_id
            LEFT JOIN device_credential c ON c.org_id=d.org_id AND c.device_id=d.id
            WHERE d.org_id={Org} AND (cardinality({Branches})=0 OR d.branch_id=ANY({Branches}))
              AND ({Target}::text IS NULL OR d.id::text={Target}) AND (d.name ILIKE {Pattern} OR b.name ILIKE {Pattern})
            ORDER BY b.name,d.name,d.id LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                r.GetString(1),
                $"{r.GetString(3)} · {r.GetString(2)} · {r.GetString(6)}",
                r.GetBoolean(4) ? "Enrolled" : "Disconnected",
                r.Text(5) ?? "",
                r.GetBoolean(4) && May("device.revoke") ? [new("revoke", "Revoke access", [], true)] : []
            ),
            ct
        );
        return new("Sync outstanding work before revoking a register. Revocation stops this device reconnecting.", [], rows);
    }

    private async Task RevokeAsync(DeskEdit edit, CancellationToken ct)
    {
        var id = Guid.Parse(edit.Id);
        if (
            await Db.ExecuteAsync(
                $"""
                UPDATE device_credential SET revoked_at=now() WHERE org_id={Org} AND device_id={id} AND revoked_at IS NULL
                """,
                ct
            ) != 1
        )
            throw Conflict();
        await Db.ExecuteAsync(
            $"""
            UPDATE cashier_session SET revoked_at=now() WHERE org_id={Org} AND device_id={id} AND revoked_at IS NULL
            """,
            ct
        );
    }
}
