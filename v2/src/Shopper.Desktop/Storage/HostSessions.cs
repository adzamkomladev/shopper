using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Registers;

namespace Shopper.Desktop.Storage;

/// <summary>Sessions the server opened on this till, kept with their proof until every sale made in them is uploaded.</summary>
internal static class HostSessions
{
    public static void Keep(SqliteConnection db, RegisterFile register, LoginResponse session) =>
        db.Execute(
            $"""
            INSERT INTO host_session (id, org_id, device_id, branch_id, user_id, role_name, issued_at, expires_at, permissions, proof)
            VALUES ({session.Id}, {register.OrgId}, {register.DeviceId}, {register.BranchId}, {session.UserId},
              {session.RoleName}, {session.IssuedAt}, {session.ExpiresAt},
              {JsonSerializer.Serialize([.. session.Permissions], LocalJson.Default.ListString)}, {session.Token})
            ON CONFLICT (id) DO NOTHING
            """
        );

    public static LoginResponse? Find(SqliteConnection db, Guid id, string userName) =>
        db.First(
            $"""
            SELECT id, proof, issued_at, expires_at, permissions, role_name, user_id FROM host_session WHERE id = {id}
            """,
            r => new LoginResponse(
                r.Id(0),
                r.GetString(1),
                r.Time(2),
                r.Time(3),
                JsonSerializer.Deserialize(r.GetString(4), LocalJson.Default.ListString)!,
                r.GetString(5),
                r.Id(6),
                userName
            )
        );
}
