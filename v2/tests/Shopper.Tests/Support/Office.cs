namespace Shopper.Tests.Support;

/// <summary>A separate platform organisation with a reviewer signed in using the demo owner's password.</summary>
public static class Office
{
    public static async Task<Guid> CreateAsync(Database db)
    {
        var org = Guid.CreateVersion7();
        var role = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            INSERT INTO org(id,name,slug) VALUES('{org}','Review office','review-office');
            INSERT INTO role(id,org_id,name,protected_owner) VALUES('{role}','{org}','Reviewer',true);
            INSERT INTO "user"(id,org_id,email,name,email_verified) VALUES('{user}','{org}','reviewer@office.test','Reviewer',true);
            INSERT INTO account(org_id,account_id,provider_id,user_id,password)
            SELECT '{org}','{user}',provider_id,'{user}',password FROM account a JOIN "user" u ON u.id=a.user_id WHERE u.email='ama@makola.test';
            INSERT INTO member(org_id,organization_id,user_id,role_id) VALUES('{org}','{org}','{user}','{role}');
            INSERT INTO permission(org_id,code) VALUES('{org}','platform.tenant.read'),('{org}','platform.kyb.review');
            INSERT INTO role_permission(org_id,role_id,permission_id) SELECT '{org}','{role}',id FROM permission WHERE org_id='{org}';
            """
        );
        return org;
    }
}
