using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Ams.Application.Features.SubmissionIntake;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class ConfiguredCoverageTests
{
    [Theory]
    [InlineData("Text")]
    [InlineData("Number")]
    [InlineData("Decimal")]
    [InlineData("Boolean")]
    [InlineData("Date")]
    public void ConfiguredTypes_ValidateExactTypedValues(string type)
    {
        var definition = Definition(type);
        var value = type switch
        {
            "Text" => new IntakeCoverageFieldValue { FieldCode = "FIELD", ValueText = "Supplied value" },
            "Boolean" => new IntakeCoverageFieldValue { FieldCode = "FIELD", ValueBoolean = false },
            "Date" => new IntakeCoverageFieldValue { FieldCode = "FIELD", ValueDate = new(2026, 1, 1) },
            _ => new IntakeCoverageFieldValue { FieldCode = "FIELD", ValueDecimal = 0 }
        };
        var request = new SubmissionCoverageValues { IntakeCoverageDefinitionId = definition.IntakeCoverageDefinitionId, Fields = [value] };
        Assert.Same(definition, IntakeCoverageValidator.Validate(request, definition.LobId!.Value, [definition]));
        var restored = JsonSerializer.Deserialize<SubmissionCoverageValues>(JsonSerializer.Serialize(request))!;
        Assert.Same(definition, IntakeCoverageValidator.Validate(restored, definition.LobId.Value, [definition]));
        value.ValueText = "Second type";
        if (type != "Text") Assert.Throws<ValidationException>(() => IntakeCoverageValidator.Validate(request, definition.LobId.Value, [definition]));
    }

    [Fact]
    public void Configuration_RejectsUnknownFieldsWrongLobMissingRequiredAndUnmappedCoverage()
    {
        var definition = Definition("Boolean");
        var request = new SubmissionCoverageValues { IntakeCoverageDefinitionId = definition.IntakeCoverageDefinitionId, OccurrenceLimit = 1 };
        Assert.Throws<ValidationException>(() => IntakeCoverageValidator.Validate(request, definition.LobId!.Value, [definition]));
        request.Fields = [new() { FieldCode = "UNKNOWN", ValueBoolean = true }];
        Assert.Throws<ValidationException>(() => IntakeCoverageValidator.Validate(request, definition.LobId!.Value, [definition]));
        request.Fields[0].FieldCode = "FIELD";
        Assert.Throws<ValidationException>(() => IntakeCoverageValidator.Validate(request, Guid.NewGuid(), [definition]));
        definition.LobId = null;
        Assert.Throws<ValidationException>(() => IntakeCoverageValidator.Validate(request, Guid.NewGuid(), [definition]));
    }

    [SqlIntegrationFact]
    public async Task LiveCatalog_CoversAllSourcesAndTypedFieldsRollbackAtomically()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        var reader = new IntakeCoverageCatalogRepository(factory);
        var repository = new SubmissionRepository(factory);
        using var probe = await factory.CreateOpenConnectionAsync();
        var tenant = await probe.QueryFirstAsync<Guid>("SELECT TOP(1) TenantId FROM Submissions.IntakeCoverageDefinition WHERE IsDeleted=0;");
        var catalog = await reader.GetAsync(tenant);
        Assert.Empty(await reader.GetAsync(Guid.NewGuid()));
        Assert.NotEmpty(catalog);
        Assert.Equal(await probe.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Submissions.IntakeCoverageDefinition WHERE TenantId=@tenant AND IsActive=1 AND IsDeleted=0;", new { tenant }), catalog.Count);
        foreach (var definition in catalog.Where(d => d.CoverageName is "Commercial Auto" or "Commercial Property" or "Commercial Umbrella"))
            Assert.NotNull(definition.LobId);
        var line = await probe.QueryFirstAsync<(Guid SubmissionId, Guid LobId, Guid SubmissionLineId)>(@"
SELECT TOP(1) sl.SubmissionId,sl.LobId,sl.SubmissionLineId FROM Submissions.SubmissionLine sl
JOIN Submissions.Submission s ON s.SubmissionId=sl.SubmissionId AND s.TenantId=sl.TenantId
WHERE sl.TenantId=@tenant AND sl.IsDeleted=0 AND s.IsDeleted=0
AND (SELECT COUNT(*) FROM Submissions.IntakeCoverageDefinition d WHERE d.TenantId=sl.TenantId AND d.LobId=sl.LobId AND d.IsActive=1 AND d.IsDeleted=0)>=2
AND NOT EXISTS(SELECT 1 FROM Submissions.SubmissionLineCoverageRequirement cr WHERE cr.TenantId=sl.TenantId AND cr.SubmissionLineId=sl.SubmissionLineId AND cr.IsDeleted=0)
AND (SELECT COUNT(*) FROM Submissions.SubmissionLine x WHERE x.SubmissionId=sl.SubmissionId AND x.TenantId=sl.TenantId AND x.LobId=sl.LobId AND x.IsDeleted=0)=1;", new { tenant });
        var definitions = catalog.Where(d => d.LobId == line.LobId).Take(2).ToArray();
        var requests = definitions.Select(d => new SubmissionLineCoverageRequirementRequest
        {
            LobId = line.LobId, IntakeCoverageDefinitionId = d.IntakeCoverageDefinitionId, OccurrenceLimit = 1000000,
            Fields = d.Fields.Select(f => f.FieldValueTypeCode.ToUpperInvariant() switch
            {
                "BOOLEAN" => new IntakeCoverageFieldValue { FieldCode = f.FieldCode, ValueBoolean = false },
                "NUMBER" or "DECIMAL" => new IntakeCoverageFieldValue { FieldCode = f.FieldCode, ValueDecimal = 0 },
                "DATE" => new IntakeCoverageFieldValue { FieldCode = f.FieldCode, ValueDate = new(2026, 1, 1) },
                _ => new IntakeCoverageFieldValue { FieldCode = f.FieldCode, ValueText = "User test input" }
            }).ToList()
        }).ToArray();
        var runner = new PromotionTransaction(factory);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync(tenant, Guid.NewGuid(), async () =>
        {
            await repository.SaveCoverageRequirementsAsync(line.SubmissionId, tenant, requests, null);
            var saved = (await repository.GetLinesAsync(line.SubmissionId)).Single(l => l.SubmissionLineId == line.SubmissionLineId).CoverageRequirements;
            Assert.Equal(2, saved.Count);
            Assert.Equal(requests.Sum(r => r.Fields.Count), saved.Sum(r => r.Fields.Count));
            foreach (var row in saved) Assert.NotNull(row.CoverageName);
            return await Task.FromException<bool>(new InvalidOperationException("Rollback configured coverage fixture"));
        }, CancellationToken.None));
        Assert.Equal(0, await probe.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Submissions.SubmissionLineCoverageRequirement WHERE TenantId=@tenant AND SubmissionLineId=@SubmissionLineId;", new { tenant, line.SubmissionLineId }));
    }

    [SqlIntegrationFact]
    public async Task CommercialMappings_ResolveDistinctLinesAndPreserveConfiguredFields()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        using var probe = await factory.CreateOpenConnectionAsync();
        var tenants = (await probe.QueryAsync<Guid>("SELECT DISTINCT TenantId FROM Policy.PolicyCoverageDetailTemplate WHERE CoverageName IN(N'Commercial Auto',N'Commercial Property',N'Commercial Umbrella') AND IsActive=1 AND IsDeleted=0;")).ToArray();
        Assert.NotEmpty(tenants);
        foreach (var tenant in tenants)
        {
            var catalog = await new IntakeCoverageCatalogRepository(factory).GetAsync(tenant);
            var sources = (await probe.QueryAsync<(Guid TemplateId, string CoverageName)>("SELECT TemplateId,CoverageName FROM Policy.PolicyCoverageDetailTemplate WHERE TenantId=@tenant AND CoverageName IN(N'Commercial Auto',N'Commercial Property',N'Commercial Umbrella') AND IsActive=1 AND IsDeleted=0;", new { tenant })).ToArray();
            var mappedIds = new HashSet<Guid>();
            foreach (var source in sources)
            {
                var definitionId = await probe.ExecuteScalarAsync<Guid>("SELECT IntakeCoverageDefinitionId FROM Submissions.IntakeCoverageDefinition WHERE TenantId=@tenant AND TemplateId=@TemplateId AND IsActive=1 AND IsDeleted=0;", new { tenant, source.TemplateId });
                var definition = Assert.Single(catalog, d => d.IntakeCoverageDefinitionId == definitionId);
                Assert.NotNull(definition.LobId);
                Assert.True(mappedIds.Add(definition.LobId.Value));
                Assert.Equal(source.CoverageName, definition.LobName);
                Assert.Equal(await probe.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Policy.PolicyCoverageDetailTemplateField WHERE TenantId=@tenant AND TemplateId=@TemplateId AND IsDeleted=0;", new { tenant, source.TemplateId }), definition.Fields.Count);
                Assert.Equal(0, await probe.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Agency.LineOfBusiness WHERE TenantId=@tenant AND LobId=@LobId AND LobName=N'Personal Auto';", new { tenant, definition.LobId }));
                var request = new SubmissionCoverageValues
                {
                    IntakeCoverageDefinitionId = definition.IntakeCoverageDefinitionId, OccurrenceLimit = 1000000,
                    Fields = definition.Fields.Select(f => f.FieldValueTypeCode.ToUpperInvariant() switch
                    {
                        "BOOLEAN" => new IntakeCoverageFieldValue { FieldCode = f.FieldCode, ValueBoolean = false },
                        "NUMBER" or "DECIMAL" => new IntakeCoverageFieldValue { FieldCode = f.FieldCode, ValueDecimal = 0 },
                        "DATE" => new IntakeCoverageFieldValue { FieldCode = f.FieldCode, ValueDate = new(2026, 1, 1) },
                        _ => new IntakeCoverageFieldValue { FieldCode = f.FieldCode, ValueText = "Supplied test value" }
                    }).ToList()
                };
                Assert.Same(definition, IntakeCoverageValidator.Validate(request, definition.LobId.Value, catalog));
            }
        }
    }

    private static IntakeCoverageDefinition Definition(string type) => new()
    {
        IntakeCoverageDefinitionId = Guid.NewGuid(), LobId = Guid.NewGuid(), CoverageName = "Configured test coverage",
        Fields = [new() { FieldCode = "FIELD", FieldLabel = "Configured test field", FieldValueTypeCode = type, IsRequired = true }]
    };
}
