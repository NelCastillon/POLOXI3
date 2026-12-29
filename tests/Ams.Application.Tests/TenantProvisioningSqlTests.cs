using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.Tenants;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Services;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class TenantProvisioningSqlTests
{
    [SqlProvisioningFact]
    public async Task ApprovedAgencySetupInvitationAcceptanceAndActivationAreAtomicAndScoped()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = Environment.GetEnvironmentVariable("AMS_PROVISIONING_TEST_CONNECTION")! }));
        var transaction = new PromotionTransaction(factory);
        var service = new TenantProvisioningService(factory, new AmbientTransaction(), new NotificationDeliveryService(factory, null!, NullLogger<NotificationDeliveryService>.Instance));
        var marker = Guid.NewGuid();
        await Assert.ThrowsAsync<RollbackOnlyException>(() => transaction.ExecuteAsync(marker, marker, async () =>
        {
            using var cn = await factory.CreateOpenConnectionAsync(default);
            var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            foreach (var file in new[] { "0197_TenantAdministratorInvitations.sql", "0115_TenantBindWorkflowConfiguration.sql" })
                foreach (var batch in System.Text.RegularExpressions.Regex.Split(File.ReadAllText(Path.Combine(root,"src/Ams.Infrastructure/Migrations",file)), @"(?im)^\s*GO\s*$"))
                    if (!string.IsNullOrWhiteSpace(batch)) await cn.ExecuteAsync(batch);
            await cn.ExecuteAsync("SET XACT_ABORT OFF;");
            var applicant = await cn.QuerySingleAsync<Applicant>("SELECT TOP(1) RequestId,TenantId,AdministratorEmail FROM Core.TenantOnboardingRequest WHERE StatusCode=N'Approved' AND VerifiedDateUtc IS NOT NULL AND IsDeleted=0 ORDER BY CreatedDateUtc DESC");
            var actor = await cn.ExecuteScalarAsync<Guid>("SELECT TOP(1) UserId FROM IAM.[User] WHERE TenantId=@TenantId AND IsDeleted=0", applicant);
            var tenant = Guid.NewGuid();
            await cn.ExecuteAsync("""
INSERT Core.Tenant(TenantId,TenantCode,TenantName,DefaultCurrencyCode,DefaultCountryCode,DefaultTimeZoneId,StatusCode,IsActive)
SELECT @tenant,CONVERT(nvarchar(36),@tenant),AgencyName,t.DefaultCurrencyCode,t.DefaultCountryCode,t.DefaultTimeZoneId,N'Provisioning',0
FROM Core.TenantOnboardingRequest r JOIN Core.Tenant t ON t.TenantId=r.TenantId WHERE RequestId=@RequestId;
UPDATE Core.TenantOnboardingRequest SET ProvisionedTenantId=@tenant WHERE RequestId=@RequestId;
""", new { tenant, applicant.RequestId });
            var form = await cn.QuerySingleAsync<TenantProvisioningSetupRequest>("""
SELECT LegalName,ContactFirstName,ContactLastName,ContactEmail,ContactPhone,StreetAddress,City,State,ZipCode,
(SELECT TOP(1) BranchCode FROM Agency.Branch WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY IsHeadquarters DESC) BranchCode,
(SELECT TOP(1) BranchName FROM Agency.Branch WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY IsHeadquarters DESC) BranchName
FROM Agency.Profile WHERE TenantId=@TenantId AND IsDeleted=0;
""", applicant);
            form.SourceTenantId = applicant.TenantId;
            await service.SetupAsync(tenant, form, actor, default);
            var repository = new Ams.Infrastructure.Persistence.Repositories.TenantRepository(factory);
            await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(() => repository.SetStatusAsync(tenant,"Active",actor));
            Assert.Equal(0, await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM DMS.DocumentGroup g JOIN DMS.DocumentCategory c ON c.DocumentCategoryId=g.CategoryId WHERE g.TenantId=@tenant AND c.TenantId<>@tenant", new { tenant }));
            await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(() => service.SetupAsync(tenant, form, actor, default));
            await service.IssueAsync(tenant, actor, default);
            var first = Assert.Single(await service.GetInvitationsAsync(tenant, default));
            var firstToken = await ReadTokenAsync(cn, first.InvitationId);
            await service.IssueAsync(tenant, actor, default);
            await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => service.AcceptAsync(new(firstToken,"SecurePassword42!","SecurePassword42!"), default));
            var invitations = await service.GetInvitationsAsync(tenant, default);
            Assert.NotNull(invitations.Single(i => i.InvitationId == first.InvitationId).RevokedDateUtc);
            var current = invitations.Single(i => i.RevokedDateUtc is null);
            var body = await cn.ExecuteScalarAsync<string>("SELECT n.Body FROM Core.Notification n JOIN Core.TenantAdministratorInvitation i ON i.NotificationId=n.NotificationId WHERE i.InvitationId=@InvitationId", current);
            var token = System.Text.RegularExpressions.Regex.Match(body!, "#([A-F0-9]{64})").Groups[1].Value;
            Assert.Equal(64, token.Length);
            await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(() => service.RevokeAsync(applicant.TenantId, current.InvitationId, actor, default));
            await cn.ExecuteAsync("UPDATE Core.TenantAdministratorInvitation SET CreatedDateUtc=DATEADD(day,-2,SYSUTCDATETIME()),ExpiresDateUtc=DATEADD(day,-1,SYSUTCDATETIME()) WHERE InvitationId=@InvitationId",current);
            await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => service.AcceptAsync(new(token,"SecurePassword42!","SecurePassword42!"), default));
            await cn.ExecuteAsync("UPDATE Core.TenantAdministratorInvitation SET ExpiresDateUtc=DATEADD(day,1,SYSUTCDATETIME()) WHERE InvitationId=@InvitationId",current);
            await service.RevokeAsync(tenant,current.InvitationId,actor,default);
            await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => service.AcceptAsync(new(token,"SecurePassword42!","SecurePassword42!"), default));
            await service.IssueAsync(tenant,actor,default);
            current = (await service.GetInvitationsAsync(tenant,default)).Single(i => i.RevokedDateUtc is null);
            token = await ReadTokenAsync(cn,current.InvitationId);
            Assert.Equal(0,await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM IAM.[User] WHERE TenantId=@tenant",new { tenant }));
            await service.AcceptAsync(new(token,"SecurePassword42!","SecurePassword42!"), default);
            await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => service.AcceptAsync(new(token,"SecurePassword42!","SecurePassword42!"), default));
            Assert.Equal(0, await cn.ExecuteScalarAsync<int>("SELECT CONVERT(int,IsActive) FROM Core.Tenant WHERE TenantId=@tenant", new { tenant }));
            var readiness = await repository.GetReadinessAsync(tenant);
            Assert.NotNull(readiness);
            Assert.True(readiness.IsReady, string.Join(" ",readiness.Blockers));
            await repository.SetStatusAsync(tenant,"Active",actor);
            Assert.Equal(1, await cn.ExecuteScalarAsync<int>("SELECT CONVERT(int,IsActive) FROM Core.Tenant WHERE TenantId=@tenant", new { tenant }));
            Assert.Equal(1, await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM IAM.[User] u JOIN IAM.UserRole ur ON ur.UserId=u.UserId JOIN IAM.Role r ON r.RoleId=ur.RoleId WHERE u.TenantId=@tenant AND r.TenantId=@tenant AND ur.TenantId=@tenant AND r.RoleCode=N'TENANT_ADMIN'", new { tenant }));
            throw new RollbackOnlyException();
#pragma warning disable CS0162
            return true;
#pragma warning restore CS0162
        }, default));
    }

    private static async Task<string> ReadTokenAsync(System.Data.IDbConnection cn,Guid invitationId)
    {
        var body = await cn.ExecuteScalarAsync<string>("SELECT n.Body FROM Core.Notification n JOIN Core.TenantAdministratorInvitation i ON i.NotificationId=n.NotificationId WHERE i.InvitationId=@invitationId",new { invitationId });
        return System.Text.RegularExpressions.Regex.Match(body!,"#([A-F0-9]{64})").Groups[1].Value;
    }

    private sealed class AmbientTransaction : IPromotionTransaction
    {
        public Task<T> ExecuteAsync<T>(Guid tenantId, Guid intakeSessionId, Func<Task<T>> action, CancellationToken ct) => action();
    }
    private sealed class RollbackOnlyException : Exception;
    private sealed record Applicant(Guid RequestId,Guid TenantId,string AdministratorEmail);
}

public sealed class SqlProvisioningFactAttribute : FactAttribute
{
    public SqlProvisioningFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AMS_PROVISIONING_TEST_CONNECTION")))
            Skip = "Set AMS_PROVISIONING_TEST_CONNECTION to run rollback-only SQL lifecycle validation.";
    }
}
