using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Ams.Application.Features.ChatIntake;
using Ams.Application.Features.SubmissionIntake;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class SubmissionCoverageRequirementTests
{
    [Fact]
    public void CoverageAndNotes_RoundTripSeparately()
    {
        var facts = new ChatIntakeFacts
        {
            Notes = "Call the applicant before scheduling.",
            CoverageRequirements = [new() { LineOfBusiness = "General Liability", OccurrenceLimit = 1000000, AggregateLimit = 2000000, CoveredOperations = "Business and management consulting" }]
        };
        var restored = JsonSerializer.Deserialize<ChatIntakeFacts>(JsonSerializer.Serialize(facts))!;
        Assert.Equal(facts.Notes, restored.Notes);
        var coverage = Assert.Single(restored.CoverageRequirements);
        Assert.Equal(1000000m, coverage.OccurrenceLimit);
        Assert.Equal(2000000m, coverage.AggregateLimit);
        Assert.DoesNotContain("consulting", restored.Notes!);
    }

    [Fact]
    public void Validation_RejectsEmptyNegativeOverprecisionAndLongText()
    {
        Assert.False(IsValid(new SubmissionLineCoverageRequirementRequest { LobId = Guid.NewGuid() }));
        Assert.False(IsValid(new ChatIntakeCoverageRequirement { LineOfBusiness = "GL", OccurrenceLimit = -1 }));
        Assert.False(IsValid(new ChatIntakeCoverageRequirement { LineOfBusiness = "GL", Deductible = 1.234m }));
        Assert.False(IsValid(new ChatIntakeCoverageRequirement { LineOfBusiness = "GL", CoveredOperations = new string('a', 2001) }));
        Assert.False(IsValid(new SubmissionLineCoverageRequirementRequest { OccurrenceLimit = 1 }));
        Assert.True(IsValid(new ChatIntakeCoverageRequirement { LineOfBusiness = "GL", OccurrenceLimit = 1000000, CoveredOperations = "Consulting" }));
    }

    [Fact]
    public void Approval_ShowsCoverageOutsideNotes()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var page = File.ReadAllText(Path.Combine(root, "src", "Ams.Web", "Components", "Pages", "ChatAiIntake.razor"));
        Assert.Contains("cai-approval-coverage-title", page);
        Assert.Contains("coverage.OccurrenceLimit", page);
        Assert.Contains("coverage.AggregateLimit", page);
        Assert.Contains("coverage.CoveredOperations", page);
        Assert.DoesNotContain("cai-approval-notes", page);
    }

    [SqlIntegrationFact]
    public async Task Persistence_IsTenantScopedAndRollsBackWithPromotion()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        var runner = new PromotionTransaction(factory);
        var repository = new SubmissionRepository(factory);
        using var probe = await factory.CreateOpenConnectionAsync();
        var line = await probe.QueryFirstAsync<(Guid SubmissionId, Guid TenantId, Guid LobId, Guid SubmissionLineId)>(@"
SELECT TOP(1) sl.SubmissionId,sl.TenantId,sl.LobId,sl.SubmissionLineId FROM Submissions.SubmissionLine sl
JOIN Submissions.Submission s ON s.SubmissionId=sl.SubmissionId AND s.TenantId=sl.TenantId
WHERE sl.IsDeleted=0 AND s.IsDeleted=0 AND sl.LobId IS NOT NULL
AND NOT EXISTS(SELECT 1 FROM Submissions.SubmissionLineCoverageRequirement cr WHERE cr.TenantId=sl.TenantId AND cr.SubmissionLineId=sl.SubmissionLineId AND cr.IsDeleted=0)
AND (SELECT COUNT(*) FROM Submissions.SubmissionLine other WHERE other.SubmissionId=sl.SubmissionId AND other.TenantId=sl.TenantId AND other.LobId=sl.LobId AND other.IsDeleted=0)=1;");
        var requirements = new[] { new SubmissionLineCoverageRequirementRequest { LobId = line.LobId, OccurrenceLimit = 1000000, AggregateLimit = 2000000, CoveredOperations = "Verified test input" } };
        await Assert.ThrowsAsync<SqlException>(() => repository.SaveCoverageRequirementsAsync(line.SubmissionId, Guid.NewGuid(), requirements, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync(line.TenantId, Guid.NewGuid(), async () =>
        {
            await repository.SaveCoverageRequirementsAsync(line.SubmissionId, line.TenantId, requirements, null);
            var saved = (await repository.GetLinesAsync(line.SubmissionId)).Single(l => l.SubmissionLineId == line.SubmissionLineId).CoverageRequirement!;
            Assert.Equal(1000000m, saved.OccurrenceLimit);
            Assert.Equal(2000000m, saved.AggregateLimit);
            Assert.Equal(line.TenantId, saved.TenantId);
            return await Task.FromException<bool>(new InvalidOperationException("Rollback test fixture"));
        }, CancellationToken.None));
        Assert.Equal(0, await probe.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Submissions.SubmissionLineCoverageRequirement WHERE TenantId=@TenantId AND SubmissionLineId=@SubmissionLineId;", new { line.TenantId, line.SubmissionLineId }));
    }

    private static bool IsValid(object value) => Validator.TryValidateObject(value, new(value), [], true);
}
