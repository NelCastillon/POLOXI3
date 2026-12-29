using System.Data;
using Ams.Application.Abstractions.Persistence;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Ams.Application.Tests;

public sealed class PremiumFinanceSqlIntegrationTests
{
    [SqlIntegrationFact]
    public async Task ReadModelsAndSourceQueriesMatchDeployedSchemaAndTenantScope()
    {
        SqlMapper.AddTypeHandler(new Ams.Infrastructure.Persistence.TypeHandlers.DateOnlyTypeHandler());
        var connectionString = SqlIntegrationConnection.GetRequired();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        var tenants = (await connection.QueryAsync<Guid>("SELECT DISTINCT TenantId FROM Billing.PremiumFinanceRequest WHERE IsDeleted=0;")).AsList();
        Assert.NotEmpty(tenants);
        var repository = new PremiumFinanceRepository(new ConnectionFactory(connectionString));
        foreach (var tenant in tenants)
        {
            var workbench = await repository.GetWorkbenchAsync(tenant);
            foreach (var request in workbench.Requests)
            {
                Assert.Equal(tenant, request.TenantId);
                var detail = await repository.GetDetailAsync(tenant, request.PremiumFinanceRequestId);
                Assert.NotNull(detail);
                Assert.Null(await repository.GetDetailAsync(Guid.NewGuid(), request.PremiumFinanceRequestId));
            }
            var sources = await connection.QueryAsync<Source>("""
                SELECT TOP(3) N'Policy' SourceType, PolicyId SourceId FROM Submissions.BoundPolicy WHERE TenantId=@Tenant AND IsDeleted=0
                UNION ALL SELECT TOP(3) N'Renewal', RetentionCaseId FROM Renewal.RetentionCase WHERE TenantId=@Tenant AND IsDeleted=0
                UNION ALL SELECT TOP(3) N'Quote',q.QuoteId FROM Submissions.Quote q JOIN Submissions.Submission s ON s.SubmissionId=q.SubmissionId WHERE s.TenantId=@Tenant AND s.IsDeleted=0 AND q.IsDeleted=0;
                """, new { Tenant = tenant });
            foreach (var source in sources)
            {
                var result = await repository.GetSourceAsync(tenant, source.SourceType, source.SourceId);
                if (result is not null)
                {
                    Assert.Equal(tenant, result.TenantId);
                    if (!result.IsEligible) Assert.False(string.IsNullOrWhiteSpace(result.IneligibilityReason));
                }
                Assert.Null(await repository.GetSourceAsync(Guid.NewGuid(), source.SourceType, source.SourceId));
            }
        }
    }

    private sealed record Source(string SourceType, Guid SourceId);
    private sealed class ConnectionFactory(string connectionString) : ISqlConnectionFactory
    {
        public async Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
        {
            var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
    }
}
