using System.Text.Json;
using Legal.Application.Features.Intelligence;
using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class DomainPackConceptCoverageTests
{
    [Fact]
    public void Reports_evidence_only_dimensions_without_inventing_a_concept()
    {
        var pack = new DecisionDomainPackDto(Guid.NewGuid(), "PI", "PI", "Personal injury", null,
            [new("CLAIM_FRAMEWORK", "Claim framework", null), new("DUTY", "Duty", null)],
            [new("MEMO", "Memo", "CLAIM_FRAMEWORK", null)], [], [])
        {
            Concepts = [new(Guid.NewGuid(), "DUTY_CONCEPT", "duty", "Duty", null, "FACTOR", "LEGAL", null, null, null, false, false, 0, 1)]
        };

        var result = DomainPackConceptCoverageEvaluator.Evaluate(pack);

        Assert.Equal(2, result.DimensionCount);
        Assert.Equal(1, result.ConfiguredConceptCount);
        var gap = Assert.Single(result.Gaps);
        Assert.Equal("CLAIM_FRAMEWORK", gap.DimensionCode);
        Assert.Equal(1, gap.ConfiguredEvidenceTypeCount);
    }

    [Fact]
    public void Response_roundtrips_coverage_and_accepts_prior_responses()
    {
        var response = new WideSearchResponse(Guid.NewGuid(), "q", "DONE", "", 1, 0, 0, "UNVERIFIED", null, [], [], [], 0)
        {
            DomainPackConceptCoverage = new("PI", 1, 0, [new("CLAIM_FRAMEWORK", "Claim framework", 1)])
        };
        var roundtrip = JsonSerializer.Deserialize<WideSearchResponse>(JsonSerializer.Serialize(response));
        Assert.Single(roundtrip!.DomainPackConceptCoverage!.Gaps);
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(response))!.AsObject();
        legacy.Remove("DomainPackConceptCoverage");
        Assert.Null(JsonSerializer.Deserialize<WideSearchResponse>(legacy.ToJsonString())!.DomainPackConceptCoverage);
    }
}
