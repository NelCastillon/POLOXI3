using System.Text.Json;
using Legal.Application.Features.Intelligence;
using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class MatterIntegrityAssessmentTests
{
    private static MatterContextField Field(string label, string value) => new(label, value, MatterFieldProvenance.Supplied);
    private static MatterContextSnapshot Snapshot(string subtype, string stage = "Negotiation", string settlement = "Disbursed") =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Assess resolution", "PERSONAL_INJURY", null,
            [Field("Subtype", subtype)], [], [Field("Current Stage", stage), Field("Settlement Status", settlement)],
            [Field("Treatment Summary (alleged)", "Ongoing rehabilitation")], []);

    [Fact]
    public void Wrongful_death_and_disbursement_remain_attributed_review_gaps()
    {
        var result = MatterIntegrityEvaluator.Evaluate(Snapshot("Wrongful Death"));
        Assert.Equal("PARTIAL", result.Status);
        Assert.True(result.RequiresReview);
        var claim = Assert.Single(result.Findings, f => f.Code == "CLAIM_FRAMEWORK_PREREQUISITES");
        Assert.Equal("CRITICAL", claim.Severity);
        Assert.Contains("Subtype", claim.SourceFields);
        Assert.Contains("cannot establish", claim.Description);
        var lifecycle = Assert.Single(result.Findings, f => f.Code == "SETTLEMENT_STAGE_RECONCILIATION");
        Assert.Contains("Settlement Status", lifecycle.SourceFields);
        Assert.Contains("Current Stage", lifecycle.SourceFields);
        Assert.Contains("may refer to different events", lifecycle.Description);
        Assert.Equal("CRITICAL", lifecycle.Severity);
    }

    [Fact]
    public void Corrected_subtype_removes_only_claim_framework_finding()
    {
        var result = MatterIntegrityEvaluator.Evaluate(Snapshot("Motor Vehicle Accident"));
        Assert.DoesNotContain(result.Findings, f => f.Code == "CLAIM_FRAMEWORK_PREREQUISITES");
        Assert.Contains(result.Findings, f => f.Code == "SETTLEMENT_STAGE_RECONCILIATION");
        Assert.True(result.RequiresReview);
    }

    [Fact]
    public void Structured_sample_flags_policy_damages_deadline_and_statutory_theory()
    {
        var policy = Guid.NewGuid();
        var damage = Guid.NewGuid();
        var deadline = Guid.NewGuid();
        var snapshot = Snapshot("Wrongful Death") with
        {
            LegalScope = [Field("Court Level (supplied, pending validation)", "Court of Appeals")],
            PersonalInjuryProfile = [Field("Current Stage", "Demand"), Field("Settlement Status", "Disbursed"), Field("Litigation Status", "Discovery")],
            Facts = [Field("Liability Summary (alleged)", "Negligence per se based on a safety statute")]
        };
        var profile = new PersonalInjuryProfileDto(snapshot.MatterId)
        {
            IncidentTypeCode = "Side-impact Collision",
            InsurancePolicies = [new() { Id = policy, CoverageTypeCode = "Homeowners" }],
            Damages = [new() { Id = damage, DamageTypeCode = "Lost Earning Capacity", IsEconomic = false }],
            Deadlines = [new() { Id = deadline, RuleSourceCode = "Discovery Rule", VerificationState = "Calculated" }]
        };

        var result = MatterIntegrityEvaluator.Evaluate(snapshot, profile: profile);

        Assert.Contains(result.Findings, f => f.Code == "SETTLEMENT_STAGE_RECONCILIATION" && f.SourceFields.Contains("Litigation Status"));
        Assert.Contains(result.Findings, f => f.Code == "FORUM_POSTURE_RECONCILIATION");
        Assert.Contains(result.Findings, f => f.Code == "STATUTORY_THEORY_REVIEW");
        Assert.Contains(result.Findings, f => f.Code == "POLICY_EXPOSURE_REVIEW" && f.SourceFields.Any(s => s.Contains(policy.ToString())));
        Assert.Contains(result.Findings, f => f.Code == "DAMAGE_CLASSIFICATION_REVIEW" && f.SourceFields.Any(s => s.Contains(damage.ToString())));
        Assert.Contains(result.Findings, f => f.Code == "LIMITATIONS_ACCRUAL_REVIEW" && f.SourceFields.Any(s => s.Contains(deadline.ToString())));
    }

    [Fact]
    public void Unrelated_policy_economic_damage_and_verified_deadline_are_not_flagged()
    {
        var snapshot = Snapshot("Motor Vehicle Accident", "Treatment", "Not Started");
        var profile = new PersonalInjuryProfileDto(snapshot.MatterId)
        {
            IncidentTypeCode = "Slip and Fall",
            InsurancePolicies = [new() { Id = Guid.NewGuid(), CoverageTypeCode = "Homeowners" }],
            Damages = [new() { Id = Guid.NewGuid(), DamageTypeCode = "Lost Earning Capacity", IsEconomic = true }],
            Deadlines = [new() { Id = Guid.NewGuid(), RuleSourceCode = "Discovery Rule", VerificationState = "Attorney Confirmed" }]
        };
        var result = MatterIntegrityEvaluator.Evaluate(snapshot, profile: profile);
        Assert.DoesNotContain(result.Findings, f => f.Code is "POLICY_EXPOSURE_REVIEW" or "DAMAGE_CLASSIFICATION_REVIEW" or "LIMITATIONS_ACCRUAL_REVIEW");
        Assert.Equal("PARTIAL", result.Status);
    }

    [Fact]
    public void Missing_context_and_failed_profile_are_not_clean_reviews()
    {
        var unavailable = MatterIntegrityEvaluator.Evaluate(null);
        Assert.Equal("UNAVAILABLE", unavailable.Status);
        Assert.True(unavailable.RequiresReview);
        var partial = MatterIntegrityEvaluator.Evaluate(Snapshot("Motor Vehicle Accident", "Discovery", "Pending"), true);
        Assert.Contains(partial.Findings, f => f.Code == "PROFILE_UNAVAILABLE");
        Assert.True(partial.RequiresReview);
    }

    [Fact]
    public void High_severity_finding_requires_review_even_without_critical_findings()
    {
        var snapshot = Snapshot("Motor Vehicle Accident", "Treatment", "Pending") with
        {
            Facts = [Field("Liability Summary (alleged)", "Negligence per se")]
        };
        var result = MatterIntegrityEvaluator.Evaluate(snapshot);
        Assert.All(result.Findings, finding => Assert.Equal("HIGH", finding.Severity));
        Assert.NotEmpty(result.Findings);
        Assert.True(result.RequiresReview);
    }

    [Fact]
    public void Unknown_integrity_status_requires_review()
    {
        Assert.True(new MatterIntegrityAssessment("FAILED", []).RequiresReview);
    }

    [Fact]
    public void Response_roundtrips_findings_and_accepts_older_json()
    {
        var response = new WideSearchResponse(Guid.NewGuid(), "Question", "DONE", "", 1, 0, 0m, "UNVERIFIED", null, [], [], [], 0)
        { MatterIntegrity = MatterIntegrityEvaluator.Evaluate(Snapshot("Wrongful Death")), PropositionProvenancePersistenceFailed = true };
        var roundtrip = JsonSerializer.Deserialize<WideSearchResponse>(JsonSerializer.Serialize(response));
        Assert.Contains(roundtrip!.MatterIntegrity!.Findings, f => f.Code == "CLAIM_FRAMEWORK_PREREQUISITES");
        Assert.True(roundtrip.PropositionProvenancePersistenceFailed);
        var older = JsonSerializer.Deserialize<WideSearchResponse>("{\"WideExecutionId\":\"00000000-0000-0000-0000-000000000000\",\"Query\":\"Question\",\"StatusCode\":\"DONE\",\"TerminationReasonCode\":\"\",\"DepthReached\":1,\"LlmCallCount\":0,\"FinalConfidence\":0,\"AnswerVerificationCode\":\"UNVERIFIED\",\"Branches\":[],\"Evidence\":[],\"SuggestedActions\":[],\"DurationMilliseconds\":0}");
        Assert.Null(older!.MatterIntegrity);
        Assert.Null(older.PropositionProvenancePersistenceFailed);
    }
}
