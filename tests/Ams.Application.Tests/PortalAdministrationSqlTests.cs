using Ams.Application.Features.PortalInvites;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class PortalAdministrationSqlTests
{
    [PortalSqlFact]
    public async Task MigrationAndRepositories_KeepConfigurationAndInvitationRecordsTenantScoped()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions
        {
            ConnectionString = Environment.GetEnvironmentVariable("AMS_PORTAL_TEST_CONNECTION")!
        }));
        var config = new PortalConfigRepository(factory);
        var invites = new PortalInviteRepository(factory);
        var marker = Guid.NewGuid();
        var transaction = new PromotionTransaction(factory);

        await Assert.ThrowsAsync<RollbackOnlyException>(() => transaction.ExecuteAsync<bool>(marker, marker, async () =>
        {
            using var connection = await factory.CreateOpenConnectionAsync();
            using var resource = typeof(PortalConfigRepository).Assembly.GetManifestResourceStream(
                "Ams.Infrastructure.Migrations.0200_PortalAdministration.sql");
            Assert.NotNull(resource);
            using var reader = new StreamReader(resource);
            var sql = await reader.ReadToEndAsync();
            await connection.ExecuteAsync(sql);
            await connection.ExecuteAsync(sql);

            var contact = await connection.QueryFirstAsync<ContactFixture>("""
                SELECT TOP (1) c.TenantId, c.AccountId, c.ContactId, LTRIM(RTRIM(c.Email)) AS Email
                FROM Client.Contact c
                JOIN Client.Account a ON a.AccountId = c.AccountId AND a.TenantId = c.TenantId AND a.IsDeleted = 0
                JOIN Core.Tenant t ON t.TenantId = c.TenantId
                WHERE c.IsDeleted = 0 AND c.StatusCode = 'Active' AND NULLIF(LTRIM(RTRIM(c.Email)), '') IS NOT NULL
                ORDER BY c.ContactId;
                """);
            var otherTenant = Guid.NewGuid();
            var id = await config.CreateAsync(new(contact.TenantId, "PortalSqlTest", marker.ToString("N"), "Test configuration", null, null, null, 0));
            Assert.Null(await config.GetByIdAsync(otherTenant, id));
            Assert.False(await config.UpdateAsync(otherTenant, id, new("updated", "Updated", null, null, null, true, 0)));
            Assert.False(await config.DeleteAsync(otherTenant, id));
            Assert.Equal("Test configuration", (await config.GetByIdAsync(contact.TenantId, id))?.Name);
            Assert.True(await config.DeleteAsync(contact.TenantId, id));
            Assert.Null(await config.GetByIdAsync(contact.TenantId, id));

            var request = new CreatePortalInviteRequest
            {
                TenantId = contact.TenantId,
                AccountId = contact.AccountId,
                ContactId = contact.ContactId,
                InviteEmail = contact.Email,
                ExpiresDateUtc = await connection.ExecuteScalarAsync<DateTime>("SELECT DATEADD(day, 1, SYSUTCDATETIME());")
            };
            request.AccountId = Guid.NewGuid();
            Assert.Equal(Guid.Empty, await invites.CreateAsync(request));
            request.AccountId = contact.AccountId;
            var inviteId = await invites.CreateAsync(request);
            Assert.NotEqual(Guid.Empty, inviteId);
            Assert.Null(await invites.GetByIdAsync(otherTenant, inviteId));
            var invite = await invites.GetByIdAsync(contact.TenantId, inviteId);
            Assert.NotNull(invite);
            Assert.Equal("Pending", invite.StatusCode);
            Assert.Null(invite.SentDateUtc);
            Assert.Null(invite.AcceptedDateUtc);
            throw new RollbackOnlyException();
        }, default));
    }

    private sealed record ContactFixture(Guid TenantId, Guid AccountId, Guid ContactId, string Email);
    private sealed class RollbackOnlyException : Exception;
}

public sealed class PortalSqlFactAttribute : FactAttribute
{
    public PortalSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AMS_PORTAL_TEST_CONNECTION")))
            Skip = "Set AMS_PORTAL_TEST_CONNECTION to an isolated AMS SQL Server test database with an active contact and account.";
    }
}
