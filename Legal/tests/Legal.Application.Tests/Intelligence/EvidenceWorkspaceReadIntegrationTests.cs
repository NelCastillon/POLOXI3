using System.Data;
using Dapper;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Features.Intelligence.Decision;
using Legal.Infrastructure.Persistence.Repositories;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class EvidenceWorkspaceReadIntegrationTests
{
    [Fact]
    public async Task ExistingRecordWorkspaceAndSearchAreTenantScopedAndReadOnly()
    {
        var connectionString = Environment.GetEnvironmentVariable("LEGAL_EVIDENCE_READ_SQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        var factory = new ReadConnectionFactory(connectionString);
        using var connection = await factory.CreateOpenConnectionAsync();
        var scope = await connection.QueryFirstAsync<ExistingScope>("""
            SELECT TOP(1) d.TenantId,d.DecisionMatterId MatterId,
                CONVERT(uniqueidentifier,m.UserId) ActorId
            FROM POLOXI.Legal_MatterDocument d
            JOIN SaaS.SaaS_TenantMembership m ON m.TenantId=d.TenantId AND m.IsDeleted=0 AND m.StatusCode=N'Active'
            WHERE d.IsDeleted=0 AND EXISTS(SELECT 1 FROM POLOXI.Legal_MatterDocumentVersion v JOIN POLOXI.Legal_DocumentPassage p ON p.LegalDocumentVersionId=v.LegalDocumentVersionId AND p.IsDeleted=0 WHERE v.LegalDocumentId=d.LegalDocumentId AND v.IsDeleted=0)
            ORDER BY d.CreatedDateUtc DESC;
            """);
        var corpus = new LegalDocumentCorpusRepository(factory);
        var repository = new EvidenceWorkspaceRepository(factory, corpus);
        var before = await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM POLOXI.Legal_EvidenceReviewAudit;");
        var workspace = await repository.GetAsync(scope.TenantId, scope.ActorId, scope.MatterId, false);
        Assert.Equal(scope.MatterId, workspace.MatterId);
        Assert.Equal(6, workspace.Options.Count(o => o.CategoryCode == "VIEW"));
        Assert.Equal(4, workspace.Options.Count(o => o.CategoryCode == "FILTER"));
        Assert.NotEmpty(workspace.Documents);
        Assert.All(workspace.Documents, d => Assert.Equal(scope.MatterId, d.MatterId));
        var document = workspace.Documents.First(d => d.Versions.Count > 0);
        var empty = await repository.SearchAsync(scope.TenantId, scope.ActorId, scope.MatterId, new("record", []), false);
        Assert.Empty(empty.Hits);
        Assert.Equal(0, empty.DocumentScopeCount);
        var result = await repository.SearchAsync(scope.TenantId, scope.ActorId, scope.MatterId, new("record", [document.LegalDocumentId], PageSize: 10), false);
        Assert.All(result.Hits, h => Assert.Equal(document.LegalDocumentId, h.LegalDocumentId));
        Assert.InRange(result.Hits.Count, 0, 10);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.SearchAsync(scope.TenantId, scope.ActorId, scope.MatterId, new("record", [Guid.NewGuid()]), false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.GetAsync(Guid.NewGuid(), scope.ActorId, scope.MatterId, false));
        Assert.Equal(before, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM POLOXI.Legal_EvidenceReviewAudit;"));
    }

    private sealed record ExistingScope(Guid TenantId, Guid MatterId, Guid ActorId);
    private sealed class ReadConnectionFactory(string connectionString) : ISqlConnectionFactory
    {
        public async Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
        {
            var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
    }
}
