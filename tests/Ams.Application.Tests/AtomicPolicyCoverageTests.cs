using System.ComponentModel.DataAnnotations;
using Ams.Application;
using Ams.Application.Features.PolicyCoverages;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class AtomicPolicyCoverageTests
{
    [Fact]
    public void Aggregate_RequiresOriginalSnapshotAndRemovalApproval()
    {
        var request = new SavePolicyCoverageRequest { TenantId = Guid.NewGuid(), PolicyId = Guid.NewGuid(), Update = new() { CoverageDetailId = Guid.NewGuid() }, DeleteFieldIds = [Guid.NewGuid()] };
        var errors = request.Validate(new ValidationContext(request)).ToArray();
        Assert.Contains(errors, x => x.ErrorMessage!.Contains("snapshot"));
        Assert.Contains(errors, x => x.ErrorMessage!.Contains("Confirm removal"));
    }

    [SqlIntegrationFact]
    public async Task Aggregate_CommitsTogetherAndRejectsStaleOrForeignParents()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        var repository = new PolicyCoverageRepository(factory);
        var service = new PolicyCoverageService(repository);
        using var probe = await factory.CreateOpenConnectionAsync();
        var policy = await probe.QueryFirstAsync<(Guid TenantId, Guid PolicyId)>("SELECT TOP(1) TenantId,PolicyId FROM Policy.PolicyCoverageDetail WHERE IsDeleted=0;");
        var baseline = (await repository.GetByPolicyAsync(policy.TenantId, policy.PolicyId)).First();
        var runner = new PromotionTransaction(factory);
        var marker = "Atomic coverage rollback fixture";
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync(policy.TenantId, Guid.NewGuid(), async () =>
        {
            UpdatePolicyCoverageDetailRequest Map() => System.Text.Json.JsonSerializer.Deserialize<UpdatePolicyCoverageDetailRequest>(System.Text.Json.JsonSerializer.Serialize(baseline))!;
            var request = new SavePolicyCoverageRequest { TenantId = policy.TenantId, PolicyId = policy.PolicyId, Update = Map(), ExpectedCoverage = baseline };
            request.Update.Premium += 1;
            await service.SaveAsync(request);
            var saved = await repository.GetByIdAsync(policy.TenantId, baseline.CoverageDetailId);
            Assert.Equal(baseline.Premium + 1, saved!.Premium);
            using var scoped = await factory.CreateOpenConnectionAsync();
            Assert.True(await scoped.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Policy.PolicyAuditEvent WHERE TenantId=@TenantId AND EntityId=@CoverageDetailId AND SourceCode='PolicyCoverage';", baseline) > 0);
            await Assert.ThrowsAsync<System.Data.DBConcurrencyException>(() => service.SaveAsync(request));
            request.ExpectedCoverage = saved;
            request.PolicyId = Guid.NewGuid();
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(request));
            return await Task.FromException<bool>(new InvalidOperationException(marker));
        }, CancellationToken.None));
        Assert.Equal(marker, exception.Message);
        Assert.Equal(baseline.Premium, (await repository.GetByIdAsync(policy.TenantId, baseline.CoverageDetailId))!.Premium);
    }
}
