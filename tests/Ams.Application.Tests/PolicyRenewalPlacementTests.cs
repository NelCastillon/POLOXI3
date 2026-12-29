using Ams.Application.Features.Submissions;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class PolicyRenewalPlacementTests
{
    [SqlIntegrationFact]
    public async Task Renew_OpensPlacementWithoutCreatingPolicyOrConfirmedBind()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        var repository = new SubmissionRepository(factory);
        using var probe = await factory.CreateOpenConnectionAsync();
        var policy = await probe.QueryFirstAsync<(Guid TenantId, Guid PolicyId)>("SELECT TOP(1) p.TenantId,p.PolicyId FROM Submissions.BoundPolicy p JOIN Client.Account a ON a.TenantId=p.TenantId AND a.AccountId=p.AccountId AND a.IsDeleted=0 WHERE p.IsDeleted=0;");
        var parameters = new { policy.TenantId, policy.PolicyId };
        var policyCount = await probe.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Submissions.BoundPolicy WHERE TenantId=@TenantId;", parameters);
        var runner = new PromotionTransaction(factory);
        var marker = "Rollback renewal placement fixture";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync(policy.TenantId, Guid.NewGuid(), async () =>
        {
            var result = await repository.ExecutePolicyRegisterActionAsync(policy.PolicyId, new PolicyRegisterActionRequest { TenantId = policy.TenantId, Action = "Renew" });
            Assert.Contains("carrier-confirmed", result.Message);
            using var scoped = await factory.CreateOpenConnectionAsync();
            Assert.Equal(policyCount, await scoped.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Submissions.BoundPolicy WHERE TenantId=@TenantId;", parameters));
            var placement = await scoped.QueryFirstAsync<Guid?>("SELECT TOP(1) RenewalSubmissionId FROM Renewal.RetentionCase WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND IsDeleted=0 ORDER BY CreatedDateUtc DESC;", parameters);
            Assert.NotNull(placement);
            await repository.ExecutePolicyRegisterActionAsync(policy.PolicyId, new PolicyRegisterActionRequest { TenantId = policy.TenantId, Action = "Renew" });
            Assert.Equal(placement, await scoped.QueryFirstAsync<Guid?>("SELECT TOP(1) RenewalSubmissionId FROM Renewal.RetentionCase WHERE TenantId=@TenantId AND PolicyId=@PolicyId AND IsDeleted=0 ORDER BY CreatedDateUtc DESC;", parameters));
            return await Task.FromException<bool>(new InvalidOperationException(marker));
        }, CancellationToken.None));
        Assert.Equal(marker, error.Message);
    }
}
