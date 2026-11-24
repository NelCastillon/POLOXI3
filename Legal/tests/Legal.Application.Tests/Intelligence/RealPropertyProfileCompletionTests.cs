using System.Data;
using Dapper;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Features.Intelligence.Decision;
using Legal.Infrastructure.Persistence.Repositories;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class RealPropertyProfileCompletionTests
{
    [Fact]
    public async Task IsolatedDatabase_AllSubtypeFieldsRoundTripWithoutVerification()
    {
        var sql = Environment.GetEnvironmentVariable("REAL_PROPERTY_TEST_SQL");
        if (string.IsNullOrWhiteSpace(sql)) return;
        var target = new SqlConnectionStringBuilder(sql);
        Assert.Equal("JudzRealPropertyValidation", target.InitialCatalog);
        Assert.True(target.IntegratedSecurity);
        Assert.Contains("SQLEXPRESS", target.DataSource.ToUpperInvariant());
        Assert.True(target.DataSource.StartsWith(".\\", StringComparison.Ordinal) || target.DataSource.StartsWith("localhost\\", StringComparison.OrdinalIgnoreCase) || target.DataSource.StartsWith(Environment.MachineName + "\\", StringComparison.OrdinalIgnoreCase));
        var factory = new Factory(sql);
        using var connection = await factory.CreateOpenConnectionAsync();
        var repository = new RealPropertyRepository(factory);
        var tenant = Guid.NewGuid(); var actor = Guid.NewGuid();
        foreach (var (subtype, section, optionField, textField) in new[] {
            ("QUIET_TITLE", "TITLE_CLAIM", "TITLE_CLAIM_BASIS", "TITLE_CONTINUITY"),
            ("LANDLORD_TENANT", "TENANCY_PROTECTION", "TENANCY_PROTECTION_KIND", "TENANCY_CONFLICTS"),
            ("BOUNDARY_EASEMENT", "BOUNDARY", "RIGHT_KIND", "RIGHT_SURVEY_METHOD"),
            ("CONSTRUCTION_DEFECT", "PROJECT", "PROJECT_ROLE", "PROJECT_SCOPE") })
        {
            var matter = Guid.NewGuid();
            await connection.ExecuteAsync("""
                DECLARE @Type uniqueidentifier=(SELECT MatterTypeId FROM POLOXI.Legal_MatterType WHERE Code=N'REAL_PROPERTY' AND TenantId IS NULL AND IsDeleted=0);
                DECLARE @Subtype uniqueidentifier=(SELECT MatterSubtypeId FROM POLOXI.Legal_MatterSubtype WHERE Code=@Code AND MatterTypeId=@Type AND TenantId IS NULL AND IsDeleted=0);
                INSERT POLOXI.Legal_DecisionMatter(DecisionMatterId,Title,TenantId,MatterTypeCode,MatterTypeId,MatterSubtypeId)
                VALUES (@Matter,N'SYNTHETIC RP completion integration fixture',@Tenant,N'REAL_PROPERTY',@Type,@Subtype);
                """, new { Matter = matter, Tenant = tenant, Code = subtype });
            try
            {
                var config = await repository.GetConfigurationAsync(tenant, matter);
                Assert.Contains(config.Sections, s => s.SectionCode == section);
                Assert.Contains(config.Sections, s => s.SectionCode == "PROCEDURE");
                Assert.Contains(config.Sections, s => s.SectionCode == "EVIDENCE_REVIEW");
                Assert.All(config.Fields.Where(f => f.DataType == "OPTION"), f => Assert.Contains(config.Options, o => o.FieldCode == f.FieldCode));
                foreach (var foreign in new[] { "TITLE_CLAIM", "TENANCY_PROTECTION", "PROJECT" }.Where(s => s != section))
                    Assert.DoesNotContain(config.Sections, s => s.SectionCode == foreign);
                var fields = config.Fields.Where(f => f.SectionCode == section).ToArray();
                var values = fields.Where(f => f.IsRequired || f.FieldCode == textField).Select(f => new RealPropertyValueDto
                {
                    FieldCode = f.FieldCode,
                    TextValue = f.DataType == "OPTION" ? config.Options.First(o => o.FieldCode == f.FieldCode).Code : "Synthetic supplied account; conflicting source unresolved."
                }).ToList();
                Assert.Contains(values, v => v.FieldCode == optionField);
                var record = await repository.SaveRecordAsync(tenant, actor, matter, new() { SectionCode = section, Title = "Synthetic source account", Values = values });
                var profile = await repository.GetProfileAsync(tenant, matter);
                Assert.NotNull(profile);
                Assert.Contains(Assert.Single(profile.Records).Values, v => v.FieldCode == textField && v.TextValue!.Contains("unresolved"));
                Assert.False(Assert.Single(profile.Records).RequiresScopeReview);
                Assert.Single(await repository.GetChangesAsync(tenant, matter));
                Assert.Single(LegalSampleDocumentBuilder.BuildRealProperty(new(matter, "Synthetic", "REAL_PROPERTY", null, null, null, "DRAFT", DateTime.UtcNow, null), profile));
                await Assert.ThrowsAsync<KeyNotFoundException>(() => repository.GetProfileAsync(Guid.NewGuid(), matter));
            }
            finally
            {
                // Immutable audit rows are retained; remove fixtures only from active operational views.
                await connection.ExecuteAsync("""
                    UPDATE v SET IsDeleted=1 FROM POLOXI.Legal_RPValue v JOIN POLOXI.Legal_RPRecord r ON r.RecordId=v.RecordId AND r.TenantId=v.TenantId JOIN POLOXI.Legal_RPProfile p ON p.ProfileId=r.ProfileId AND p.TenantId=r.TenantId WHERE p.TenantId=@Tenant AND p.MatterId=@Matter;
                    UPDATE r SET IsDeleted=1 FROM POLOXI.Legal_RPRecord r JOIN POLOXI.Legal_RPProfile p ON p.ProfileId=r.ProfileId AND p.TenantId=r.TenantId WHERE p.TenantId=@Tenant AND p.MatterId=@Matter;
                    UPDATE POLOXI.Legal_RPProfile SET IsDeleted=1 WHERE TenantId=@Tenant AND MatterId=@Matter;
                    UPDATE POLOXI.Legal_DecisionMatter SET IsDeleted=1 WHERE TenantId=@Tenant AND DecisionMatterId=@Matter;
                    """, new { Tenant = tenant, Matter = matter });
            }
        }
    }
    private sealed class Factory(string sql) : ISqlConnectionFactory
    {
        public async Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
        {
            var connection = new SqlConnection(sql);
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
    }
}
