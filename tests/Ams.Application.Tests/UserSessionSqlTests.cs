using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class UserSessionSqlTests
{
    [SqlSessionFact]
    public async Task ApiSession_IsRecognizedOnlyForItsOwnerAndStopsAuthenticatingAfterRevocation()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions
        {
            ConnectionString = Environment.GetEnvironmentVariable("AMS_SESSION_TEST_CONNECTION")!
        }));
        var repository = new UserSessionRepository(factory);
        var transaction = new PromotionTransaction(factory);
        var sessionId = Guid.NewGuid();

        await Assert.ThrowsAsync<RollbackOnlyException>(() => transaction.ExecuteAsync<bool>(Guid.NewGuid(), sessionId, async () =>
        {
            using var connection = await factory.CreateOpenConnectionAsync();
            var owner = await connection.QueryFirstAsync<SessionOwner>("SELECT TOP (1) TenantId, UserId FROM IAM.[User] WHERE IsDeleted = 0 ORDER BY UserId;");
            var expiresUtc = await connection.ExecuteScalarAsync<DateTime>("SELECT DATEADD(minute, 30, SYSUTCDATETIME());");
            await repository.CreateApiSessionAsync(sessionId, owner.TenantId, owner.UserId, expiresUtc, null, null);

            Assert.True(await repository.IsActiveApiSessionAsync(sessionId, owner.TenantId, owner.UserId));
            Assert.False(await repository.IsActiveApiSessionAsync(sessionId, owner.TenantId, Guid.NewGuid()));
            Assert.False(await repository.RevokeAsync(Guid.NewGuid(), sessionId, "SQL test"));
            Assert.True(await repository.IsActiveApiSessionAsync(sessionId, owner.TenantId, owner.UserId));
            Assert.True(await repository.RevokeAsync(owner.TenantId, sessionId, "SQL test"));
            Assert.False(await repository.IsActiveApiSessionAsync(sessionId, owner.TenantId, owner.UserId));
            Assert.True((await repository.GetByIdAsync(sessionId))?.IsRevoked == true);

            throw new RollbackOnlyException();
        }, default));
    }

    private sealed record SessionOwner(Guid TenantId, Guid UserId);
    private sealed class RollbackOnlyException : Exception;
}

public sealed class SqlSessionFactAttribute : FactAttribute
{
    public SqlSessionFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AMS_SESSION_TEST_CONNECTION")))
            Skip = "Set AMS_SESSION_TEST_CONNECTION to a migrated test database with an existing user to run rollback-only validation.";
    }
}
