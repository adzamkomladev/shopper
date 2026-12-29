using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Registers;

namespace Shopper.Desktop.Storage;

/// <summary>Sessions opened on this till, kept with their proof until every sale made in them is uploaded.</summary>
internal static class HostSessions
{
    public static void Keep(SqliteConnection db, RegisterFile register, LoginResponse session, Guid? parent = null) =>
        db.Execute(
            $"""
            INSERT INTO host_session (id, org_id, device_id, branch_id, user_id, role_name, issued_at, expires_at, permissions, proof, parent_session_id,
              session_grant)
            VALUES ({session.Id}, {register.OrgId}, {register.DeviceId}, {register.BranchId}, {session.UserId},
              {session.RoleName}, {session.IssuedAt}, {session.ExpiresAt},
              {JsonSerializer.Serialize([.. session.Permissions], LocalJson.Default.ListString)}, {session.Token}, {parent},
              {session.Grant})
            ON CONFLICT (id) DO NOTHING
            """
        );

    public static LoginResponse Renew(LoginResponse parent, DateTimeOffset server)
    {
        var id = Guid.CreateVersion7();
        var issued = server.AddSeconds(-1);
        return parent with
        {
            Id = id,
            Token = $"{parent.Token}.{id}",
            IssuedAt = issued,
            ExpiresAt = issued + OfflineSession.Length,
            Permissions = [.. parent.Permissions.Where(OfflineSession.Allowed)],
        };
    }

    /// <summary>What the box needs beside a proof to know its session, or null when the proof is all there is.</summary>
    public static SessionUpload? Upload(SqliteConnection db, string proof) =>
        db.First(
            $"""
            SELECT parent_session_id,issued_at,expires_at,permissions,session_grant FROM host_session
            WHERE proof={proof} AND (parent_session_id IS NOT NULL OR session_grant IS NOT NULL)
            """,
            r => new SessionUpload(proof)
            {
                Offline = r.MaybeId(0) is { } parent
                    ? new OfflineSession(
                        parent,
                        r.Time(1),
                        r.Time(2),
                        [.. JsonSerializer.Deserialize(r.GetString(3), LocalJson.Default.ListString)!]
                    )
                    : null,
                Grant = r.IsDBNull(4) ? null : r.GetString(4),
            }
        );

    public static SessionProof Complete(SqliteConnection db, SessionProof proof) =>
        Upload(db, proof.Proof) is { } known ? proof with { Offline = known.Offline, Grant = known.Grant } : proof;

    public static LoginResponse? Find(SqliteConnection db, Guid id, string userName) =>
        db.First(
            $"""
            SELECT id, proof, issued_at, expires_at, permissions, role_name, user_id, session_grant FROM host_session WHERE id = {id}
            """,
            r => new LoginResponse(
                r.Id(0),
                r.GetString(1),
                r.Time(2),
                r.Time(3),
                JsonSerializer.Deserialize(r.GetString(4), LocalJson.Default.ListString)!,
                r.GetString(5),
                r.Id(6),
                userName,
                r.IsDBNull(7) ? null : r.GetString(7)
            )
        );
}
