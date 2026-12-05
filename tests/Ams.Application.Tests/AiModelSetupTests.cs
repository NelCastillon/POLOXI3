using System.ComponentModel.DataAnnotations;
using Ams.Application.Features.AiConfig;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class AiModelSetupTests
{
    [Fact]
    public void ChatModelSelection_RejectsEmptyIdentityAndAcceptsDefault()
    {
        var invalid = new Ams.Application.Features.ChatIntake.ChatIntakeAnalyzeRequest("Analyze this request", 0, Guid.Empty);
        Assert.False(Validator.TryValidateObject(invalid, new ValidationContext(invalid), [], true));
        var automatic = new Ams.Application.Features.ChatIntake.ChatIntakeAnalyzeRequest("Analyze this request", 0);
        Assert.True(Validator.TryValidateObject(automatic, new ValidationContext(automatic), [], true));
    }
    [SqlIntegrationFact]
    public async Task ChatModels_MatchRuntimeDefaultAndExactSelection()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        var setup = new AiModelSetupRepository(factory);
        var routing = new AiProviderRouteRepository(factory);
        using var c = await factory.CreateOpenConnectionAsync();
        var tenant = await c.QueryFirstAsync<Guid>("SELECT TOP(1) TenantId FROM AI.FeaturePolicy WHERE FeatureCode=N'CHAT.SUBMISSION.INTAKE' AND IsDeleted=0 AND IsEnabled=1;");
        var models = await setup.GetChatModelsAsync(tenant, CancellationToken.None);
        var primary = await c.ExecuteScalarAsync<Guid>("SELECT PrimaryModelDeploymentId FROM AI.FeaturePolicy WHERE TenantId=@tenant AND FeatureCode=N'CHAT.SUBMISSION.INTAKE' AND IsDeleted=0;", new { tenant });
        Assert.Equal(primary, Assert.Single(models.Where(m => m.IsDefault)).ModelDeploymentId);
        Assert.Empty(await setup.GetChatModelsAsync(Guid.NewGuid(), CancellationToken.None));
        foreach (var model in models)
        {
            var route = Assert.Single(await routing.GetDeploymentRoutesAsync(tenant, "CHAT.SUBMISSION.INTAKE", "CHAT", model.ModelDeploymentId));
            Assert.Equal(model.ModelCode, route.ModelCode);
            Assert.Equal(-1, route.Priority);
            Assert.Equal("AZURE_OPENAI", route.ProviderTypeCode);
        }
        Assert.Empty(await routing.GetDeploymentRoutesAsync(tenant, "CHAT.SUBMISSION.INTAKE", "CHAT", Guid.NewGuid()));
        Assert.Empty(await routing.GetDeploymentRoutesAsync(Guid.NewGuid(), "CHAT.SUBMISSION.INTAKE", "CHAT", primary));
    }
    [Fact]
    public void Requests_ValidateRequiredSelectionsAndLimits()
    {
        var model = new ModelSetupModelRequest();
        Assert.False(Validator.TryValidateObject(model, new ValidationContext(model), [], true));
        var request = new ModuleModelSetupRequest { FeaturePolicyId = Guid.NewGuid(), DefaultModelId = Guid.NewGuid(), MaximumOutputTokens = 0, TimeoutSeconds = 601, Temperature = 3 };
        Assert.False(Validator.TryValidateObject(request, new ValidationContext(request), [], true));
    }
    [SqlIntegrationFact]
    public async Task Crud_IsTenantScopedConcurrentAndSynchronizesRuntime()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        var runner = new PromotionTransaction(factory);
        var repo = new AiModelSetupRepository(factory);
        using var probe = await factory.CreateOpenConnectionAsync();
        var tenant = await probe.QueryFirstAsync<Guid>("SELECT TOP(1) TenantId FROM AI.ModuleModelSetup WHERE IsDeleted=0;");
        Assert.Empty((await repo.GetAsync(Guid.NewGuid(), CancellationToken.None)).Models);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync(tenant, Guid.NewGuid(), async () =>
        {
            var data = await repo.GetAsync(tenant, CancellationToken.None);
            Assert.NotEmpty(data.Models);
            var mapping = data.Modules.First();
            var model = data.Models.First(x => x.ModelSetupCatalogId == mapping.DefaultModelId);
            await Assert.ThrowsAsync<SqlException>(() => repo.DeleteAsync(tenant, Guid.NewGuid(), model.ModelSetupCatalogId, true, model.RowVersion, CancellationToken.None));
            var update = new ModuleModelSetupRequest
            {
                FeaturePolicyId = mapping.FeaturePolicyId, DefaultModelId = mapping.DefaultModelId,
                FallbackModelId = mapping.FallbackModelId, MaximumOutputTokens = mapping.MaximumOutputTokens,
                TimeoutSeconds = mapping.TimeoutSeconds, Temperature = mapping.Temperature,
                RequiresHumanReview = mapping.RequiresHumanReview, IsEnabled = !mapping.IsEnabled, RowVersion = mapping.RowVersion
            };
            await repo.SaveModuleAsync(tenant, Guid.NewGuid(), mapping.ModuleModelSetupId, update, CancellationToken.None);
            using var c = await factory.CreateOpenConnectionAsync();
            Assert.Equal(update.IsEnabled, await c.ExecuteScalarAsync<bool>("SELECT IsEnabled FROM AI.FeaturePolicy WHERE FeaturePolicyId=@id;", new { id = mapping.FeaturePolicyId }));
            await Assert.ThrowsAsync<SqlException>(() => repo.SaveModuleAsync(tenant, Guid.NewGuid(), mapping.ModuleModelSetupId, update, CancellationToken.None));
            var fresh = (await repo.GetAsync(tenant, CancellationToken.None)).Modules.First(x => x.ModuleModelSetupId == mapping.ModuleModelSetupId);
            await repo.DeleteAsync(tenant, Guid.NewGuid(), fresh.ModuleModelSetupId, false, fresh.RowVersion, CancellationToken.None);
            Assert.False(await c.ExecuteScalarAsync<bool>("SELECT IsEnabled FROM AI.FeaturePolicy WHERE FeaturePolicyId=@id;", new { id = mapping.FeaturePolicyId }));
            update.RowVersion = null;
            await repo.SaveModuleAsync(tenant, Guid.NewGuid(), null, update, CancellationToken.None);
            return await Task.FromException<bool>(new InvalidOperationException("Rollback model setup integration changes"));
        }, CancellationToken.None));
    }
}
