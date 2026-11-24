using System.Data;
using Dapper;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Features.Intelligence.Decision;
using Legal.Infrastructure.Persistence.Repositories;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class LegalSampleCorpusRepositoryTests
{
    [Fact]
    public async Task IsolatedDatabase_DirectFixturesAreAtomicUnverifiedAndTenantScoped()
    {
        var sql = Environment.GetEnvironmentVariable("REAL_PROPERTY_TEST_SQL");
        if (string.IsNullOrWhiteSpace(sql)) return;
        var target = new SqlConnectionStringBuilder(sql);
        Assert.Equal("JudzRealPropertyValidation", target.InitialCatalog);
        Assert.True(target.IntegratedSecurity);
        Assert.Contains("SQLEXPRESS", target.DataSource.ToUpperInvariant());
        Assert.True(target.DataSource.StartsWith(".\\", StringComparison.Ordinal) || target.DataSource.StartsWith("localhost\\", StringComparison.OrdinalIgnoreCase) || target.DataSource.StartsWith(Environment.MachineName + "\\", StringComparison.OrdinalIgnoreCase));
        var factory = new Factory(sql);
        var repository = new LegalSampleCorpusRepository(factory);
        using var connection = await factory.CreateOpenConnectionAsync();
        var tenant = Guid.NewGuid(); var actor = Guid.NewGuid(); var matter = Guid.NewGuid();
        await connection.ExecuteAsync("""
            INSERT POLOXI.Legal_DecisionMatter(DecisionMatterId,Title,TenantId,MatterTypeCode)
            VALUES (@Matter,N'SYNTHETIC disposable direct-insert test',@Tenant,N'PERSONAL_INJURY');
            """, new { Matter = matter, Tenant = tenant });
        try
        {
            Assert.True(await repository.IsDocumentTypeConfiguredAsync(tenant, "PERSONAL_INJURY", "SYNTHETIC_CASE_ACCOUNT"));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => repository.InsertFixturesAsync(Guid.NewGuid(), actor, matter, "PERSONAL_INJURY", [new("incident", "SYNTHETIC test")]));
            await Assert.ThrowsAsync<SqlException>(() => repository.InsertFixturesAsync(tenant, actor, matter, "PERSONAL_INJURY", [new("valid", "SYNTHETIC first"), new(new string('x', 501), "SYNTHETIC invalid filename")]));
            Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM POLOXI.Legal_MatterDocument WHERE TenantId=@Tenant AND DecisionMatterId=@Matter", new { Tenant = tenant, Matter = matter }));
            var text = "SYNTHETIC TEST ONLY\n\nTenant alleges 1200; landlord disputes receipt.";
            var first = await repository.InsertFixturesAsync(tenant, actor, matter, "PERSONAL_INJURY", [new("incident", text)]);
            Assert.Equal(1, first.DocumentsCreated);
            var repeat = await repository.InsertFixturesAsync(tenant, actor, matter, "PERSONAL_INJURY", [new("changed", "Different text")]);
            Assert.Equal(0, repeat.DocumentsCreated);
            Assert.Equal(first.DocumentIds, repeat.DocumentIds);
            var corpus = new LegalDocumentCorpusRepository(factory);
            var document = Assert.Single(await corpus.GetMatterDocumentsAsync(tenant, matter));
            Assert.Equal("SYNTHETIC_FIXTURE", document.StatusCode);
            var version = Assert.Single(document.Versions);
            Assert.Equal("NOT_SCANNED", version.MalwareStatusCode);
            Assert.Null(version.ExtractionProviderCode);
            Assert.StartsWith("fixture://", version.StorageReference);
            var passages = await corpus.GetDocumentPassagesAsync(tenant, version.LegalDocumentVersionId);
            Assert.Equal(2, passages.Count);
            Assert.All(passages, p => { Assert.Equal("PROPOSED", p.EpistemicStateCode); Assert.Equal("MANUAL_ENTRY", p.ExtractionMethodCode); Assert.Null(p.ExtractionConfidence); });
            var graph = await corpus.GetMatterEvidenceGraphAsync(tenant, matter);
            Assert.NotEmpty(graph.Evidence);
            Assert.NotEmpty(graph.Propositions);
            Assert.All(graph.Evidence, e => Assert.Equal("PROPOSED", e.EvidenceStateCode));
            Assert.All(graph.Propositions, p => { Assert.Equal("ALLEGED", p.FactStateCode); Assert.False(p.IsDecisionAuthoritative); });
            Assert.Empty(await repository.InspectLegacyAsync(tenant, matter));
        }
        finally
        {
            await connection.ExecuteAsync("""
                DELETE s FROM POLOXI.Legal_MatterPropositionSupport s JOIN POLOXI.Legal_MatterFactProposition p ON p.LegalFactPropositionId=s.LegalFactPropositionId WHERE p.TenantId=@Tenant AND p.DecisionMatterId=@Matter;
                DELETE FROM POLOXI.Legal_MatterFactProposition WHERE TenantId=@Tenant AND DecisionMatterId=@Matter;
                DELETE FROM POLOXI.Legal_MatterEvidenceItem WHERE TenantId=@Tenant AND DecisionMatterId=@Matter;
                DELETE p FROM POLOXI.Legal_DocumentPassage p JOIN POLOXI.Legal_MatterDocumentVersion v ON v.LegalDocumentVersionId=p.LegalDocumentVersionId JOIN POLOXI.Legal_MatterDocument d ON d.LegalDocumentId=v.LegalDocumentId WHERE d.TenantId=@Tenant AND d.DecisionMatterId=@Matter;
                DELETE v FROM POLOXI.Legal_MatterDocumentVersion v JOIN POLOXI.Legal_MatterDocument d ON d.LegalDocumentId=v.LegalDocumentId WHERE d.TenantId=@Tenant AND d.DecisionMatterId=@Matter;
                DELETE FROM POLOXI.Legal_MatterDocument WHERE TenantId=@Tenant AND DecisionMatterId=@Matter;
                DELETE FROM POLOXI.Legal_DecisionMatter WHERE TenantId=@Tenant AND DecisionMatterId=@Matter;
                """, new { Tenant = tenant, Matter = matter });
        }
    }
    private sealed class Factory(string connectionString) : ISqlConnectionFactory
    {
        public async Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
        {
            var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
    }
}
