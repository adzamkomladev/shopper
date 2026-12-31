using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> StaffAsync(CancellationToken ct)
    {
        var roles = await AssignableAsync(ct);
        var locations = await Db.QueryAsync(
            $"SELECT id,name FROM branch WHERE org_id={Org} ORDER BY name,id",
            r => new DeskOption(r.GetGuid(0).ToString(), r.GetString(1)),
            ct
        );
        var rows = await Db.QueryAsync(
            $"""
            SELECT u.id,u.name,u.email,r.id,r.name,r.protected_owner,m.deactivated_at IS NULL,m.xmin::text,
                coalesce(u.password_locked_until>now() OR p.locked_until>now(),false),
                (SELECT string_agg(b.name,', ' ORDER BY b.name) FROM member_branch mb JOIN branch b
                ON b.org_id=mb.org_id AND b.id=mb.branch_id WHERE mb.org_id=m.org_id AND mb.member_id=m.id)
            FROM member m JOIN "user" u ON u.org_id=m.org_id AND u.id=m.user_id
            JOIN role r ON r.org_id=m.org_id AND r.id=m.role_id
            LEFT JOIN cashier_pin p ON p.org_id=m.org_id AND p.user_id=m.user_id
            WHERE m.org_id={Org} AND ({Target}::text IS NULL OR u.id::text={Target})
              AND (u.name ILIKE {Pattern} OR u.email ILIKE {Pattern})
            ORDER BY u.name,u.id LIMIT {Limit} OFFSET {Offset}
            """,
            r =>
            {
                var active = r.GetBoolean(6);
                var actions = new List<DeskAction>();
                var role = r.GetGuid(3).ToString();
                if (
                    active
                    && May("cashier.pin.assign")
                    && (r.GetGuid(0) == Actor || (!r.GetBoolean(5) && roles.Any(x => x.Value == role)))
                )
                    actions.Add(new("pin", "Set till PIN", [new("pin", "New till PIN", Kind: "password")], true));
                if (r.GetGuid(0) != Actor && !r.GetBoolean(5) && roles.Any(x => x.Value == role))
                {
                    if (active && May("user.write") && May("branch.read") && locations.Count > 0)
                    {
                        actions.Add(new("branch", "Limit to one branch", [Choice("branch", "Branch", [.. locations])], true));
                        if (!r.IsDBNull(9))
                            actions.Add(new("all", "Allow all branches", [], true));
                    }
                    if (active && May("staff.unlock"))
                        actions.Add(new("unlock", "Unlock", [], true));
                    if (active && May("user.write") && May("role.write"))
                        actions.Add(new("role", "Change role", [Choice("role", "Role", [.. roles], role)], true));
                    if (active && IdentityReady && May("role.write"))
                        actions.Add(
                            new(
                                "verify-role",
                                "Start role check",
                                [new("phone", "Colleague’s phone number"), Choice("role", "Requested role", [.. roles], role)],
                                true
                            )
                        );
                    if (May("user.write"))
                        actions.Add(active ? new("deactivate", "Deactivate", [], true) : new("activate", "Reactivate", [], true));
                }
                return new DeskRow(
                    r.GetGuid(0).ToString(),
                    r.GetString(1),
                    $"{r.GetString(2)} · {r.GetString(4)} · {r.Text(9) ?? "All branches"}",
                    !active ? "Inactive"
                        : r.GetBoolean(8) ? "Locked"
                        : "Active",
                    r.GetString(7),
                    [.. actions]
                );
            },
            ct
        );
        DeskAction[] invite =
            Site.CanRegister && May("user.write") && May("role.write") && roles.Count > 0
                ?
                [
                    new(
                        "invite",
                        "Invite colleague",
                        [new("email", "Email", Kind: "email"), Choice("role", "Role", [new("", "Choose a role"), .. roles])]
                    ),
                ]
                : [];
        if (Site.Origin is null && May("user.write") && May("role.write") && May("cashier.pin.assign") && roles.Count > 0)
            invite =
            [
                new(
                    "create",
                    "Add colleague",
                    [
                        new("name", "Name"),
                        new("email", "Email", Kind: "email"),
                        Choice("role", "Role", [new("", "Choose a role"), .. roles]),
                        new("password", "Password (12–128 characters)", Kind: "password"),
                        new("pin", "Till PIN (4–6 digits)", Kind: "password"),
                    ],
                    true
                ),
            ];
        return new("Review branch access, unlock a colleague or change their access to this shop.", invite, rows);
    }

    private async Task MemberAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        if (edit.Action is "invite" or "create")
        {
            await AddColleagueAsync(scope, edit, ct);
            return;
        }
        var user = Guid.Parse(edit.Id);
        if (edit.Action is "branch" or "all")
        {
            var member = await Db.FirstAsync(
                $"UPDATE member SET updated_at=now() WHERE org_id={Org} AND user_id={user} RETURNING id",
                r => r.GetGuid(0),
                ct
            );
            await Db.ExecuteAsync($"DELETE FROM member_branch WHERE org_id={Org} AND member_id={member}", ct);
            if (edit.Action == "branch")
                await Db.ExecuteAsync(
                    $"""
                    INSERT INTO member_branch(org_id,member_id,branch_id)VALUES({Org},{member},{Guid.Parse(
                        edit.Values["branch"]
                    )})
                    """,
                    ct
                );
            return;
        }
        if (edit.Action == "pin")
        {
            var pin = edit.Values["pin"];
            if (pin.Length is < 4 or > 6 || !pin.All(char.IsAsciiDigit))
                throw new RuleException("MALFORMED", "Enter four to six digits.");
            var hash = PasswordHash.Create(pin);
            await Db.ExecuteAsync(
                $"""
                INSERT INTO cashier_pin(org_id,user_id,pin_hash) VALUES({Org},{user},{hash})
                ON CONFLICT(org_id,user_id) DO UPDATE SET pin_hash=excluded.pin_hash,attempts=0,locked_until=NULL
                """,
                ct
            );
            await Db.ExecuteAsync($"UPDATE member SET updated_at=now() WHERE org_id={Org} AND user_id={user}", ct);
            return;
        }
        if (edit.Action == "unlock")
        {
            await Db.ExecuteAsync(
                $"""
                UPDATE "user" SET password_attempts=0,password_locked_until=NULL WHERE org_id={Org} AND id={user}
                """,
                ct
            );
            await Db.ExecuteAsync(
                $"UPDATE cashier_pin SET attempts=0,locked_until=NULL WHERE org_id={Org} AND user_id={user}",
                ct
            );
            return;
        }
        if (edit.Action == "role")
            await Db.ExecuteAsync(
                $"UPDATE member SET role_id={Guid.Parse(edit.Values["role"])} WHERE org_id={Org} AND user_id={user}",
                ct
            );
        else
            await Db.ExecuteAsync(
                $"""
                UPDATE member SET deactivated_at=CASE WHEN {edit.Action == "deactivate"} THEN now() END
                WHERE org_id={Org} AND user_id={user}
                """,
                ct
            );
    }
}
