using System.ComponentModel.DataAnnotations;
using System.Data;
using Ams.Application.Features.PolicyLifecycle;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class PolicyScheduleTests
{
    public PolicyScheduleTests()
    {
        SqlMapper.AddTypeHandler(new Ams.Infrastructure.Persistence.TypeHandlers.DateOnlyTypeHandler());
    }
    [SqlIntegrationFact]
    public async Task Import_FieldFailureRollsBackEveryRowAndAudit()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        var repository = new PolicyScheduleRepository(factory);
        using var connection = await factory.CreateOpenConnectionAsync();
        var source = await connection.QueryFirstAsync<(Guid TenantId, Guid PolicyId, Guid DocumentId)>("SELECT TOP(1) d.TenantId,p.PolicyId,d.DocumentId FROM DMS.Document d JOIN Submissions.BoundPolicy p ON p.TenantId=d.TenantId AND p.PolicyId=d.EntityId AND p.IsDeleted=0 WHERE d.EntityName IN('Policy','Submissions.BoundPolicy') AND d.IsDeleted=0;");
        var options = (await repository.GetAsync(source.TenantId, source.PolicyId))!;
        var prefix = Guid.NewGuid().ToString("N");
        var rows = new[]
        {
            new PolicyLocationRecord { LocationNumber = prefix + "1", AddressLine1 = "Explicit rollback test input", City = "Test", StateProvince = "Test", PostalCode = "Test", CountryCode = options.Countries.First().Code },
            new PolicyLocationRecord { LocationNumber = prefix + "2", AddressLine1 = "Explicit rollback test input", City = "Test", StateProvince = "Test", PostalCode = "Test", CountryCode = "!!" }
        };
        var request = new PolicyScheduleImportRequest { TenantId = source.TenantId, PolicyId = source.PolicyId, SourceDocumentId = source.DocumentId, SourceReference = "Rollback fixture", Format = "json", Content = System.Text.Json.JsonSerializer.Serialize(rows), ConfirmVerifiedSource = true };
        await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => repository.ImportAsync(request, Guid.NewGuid()));
        Assert.DoesNotContain((await repository.GetAsync(source.TenantId, source.PolicyId))!.Locations, x => x.LocationNumber.StartsWith(prefix, StringComparison.Ordinal));
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Policy.PolicyAuditEvent WHERE TenantId=@TenantId AND SourceCode='PolicySchedule' AND AfterJson LIKE @pattern;", new { source.TenantId, pattern = "%" + prefix + "%" }));
    }
    [Fact]
    public void VerifiedImports_RequireDocumentReferenceAndExplicitVerification()
    {
        var row = new PolicyLocationRecord { TenantId = Guid.NewGuid(), PolicyId = Guid.NewGuid(), SourceDocumentId = Guid.NewGuid() };
        Assert.Contains(row.Validate(new ValidationContext(row)), x => x.ErrorMessage!.Contains("confirm verification"));
        row.SourceReference = "Verified source page";
        row.ConfirmVerifiedSource = true;
        Assert.Empty(row.Validate(new ValidationContext(row)));
    }

    [SqlIntegrationFact]
    public async Task Schedules_PersistExactParentsRejectStaleVersionsAndRollback()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        var repository = new PolicyScheduleRepository(factory);
        using var probe = await factory.CreateOpenConnectionAsync();
        var policy = await probe.QueryFirstAsync<(Guid TenantId, Guid PolicyId)>("SELECT TOP(1) TenantId,PolicyId FROM Submissions.BoundPolicy WHERE IsDeleted=0;");
        var options = await repository.GetAsync(policy.TenantId, policy.PolicyId);
        Assert.NotEmpty(options!.Countries);
        Assert.NotEmpty(options.Currencies);
        Assert.Null(await repository.GetAsync(Guid.NewGuid(), policy.PolicyId));
        var location = new PolicyLocationRecord { TenantId = policy.TenantId, PolicyId = policy.PolicyId, LocationNumber = Guid.NewGuid().ToString("N"), AddressLine1 = "Explicit integration-test input", City = "Test", StateProvince = "Test", PostalCode = "Test", CountryCode = options.Countries.First().Code };
        var runner = new PromotionTransaction(factory);
        var marker = "Rollback policy schedule fixture";
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync(policy.TenantId, Guid.NewGuid(), async () =>
        {
            var id = await repository.SaveLocationAsync(location, null);
            var saved = (await repository.GetAsync(policy.TenantId, policy.PolicyId))!.Locations.Single(x => x.PolicyLocationId == id);
            Assert.Equal(location.AddressLine1, saved.AddressLine1);
            saved.Description = "Changed test value";
            await repository.SaveLocationAsync(saved, null);
            await Assert.ThrowsAsync<DBConcurrencyException>(() => repository.SaveLocationAsync(saved, null));
            saved = (await repository.GetAsync(policy.TenantId, policy.PolicyId))!.Locations.Single(x => x.PolicyLocationId == id);
            saved.SourceDocumentId = Guid.NewGuid(); saved.SourceReference = "Test"; saved.ConfirmVerifiedSource = true;
            await Assert.ThrowsAsync<ValidationException>(() => repository.SaveLocationAsync(saved, Guid.NewGuid()));
            await Assert.ThrowsAsync<ValidationException>(() => repository.DeleteAsync(id, false, new() { TenantId = policy.TenantId, PolicyId = policy.PolicyId, RowVersion = saved.RowVersion }, null));
            await repository.DeleteAsync(id, false, new() { TenantId = policy.TenantId, PolicyId = policy.PolicyId, RowVersion = saved.RowVersion, ConfirmRemoval = true }, null);
            Assert.DoesNotContain((await repository.GetAsync(policy.TenantId, policy.PolicyId))!.Locations, x => x.PolicyLocationId == id);
            var reinsurance = new PolicyReinsuranceRecord { TenantId = policy.TenantId, PolicyId = policy.PolicyId, AgreementReference = Guid.NewGuid().ToString("N"), ReinsurerName = "Explicit integration-test input", EffectiveDate = new(2026, 1, 1), ExpirationDate = new(2027, 1, 1), CurrencyCode = options.Currencies.First().Code };
            var reinsuranceId = await repository.SaveReinsuranceAsync(reinsurance, null);
            var persisted = (await repository.GetAsync(policy.TenantId, policy.PolicyId))!.Reinsurance.Single(x => x.PolicyReinsuranceId == reinsuranceId);
            Assert.Null(persisted.CededPremium);
            Assert.Null(persisted.AttachmentAmount);
            return await Task.FromException<bool>(new InvalidOperationException(marker));
        }, CancellationToken.None));
        Assert.Equal(marker, failure.Message);
        Assert.DoesNotContain((await repository.GetAsync(policy.TenantId, policy.PolicyId))!.Locations, x => x.LocationNumber == location.LocationNumber);
    }
}
