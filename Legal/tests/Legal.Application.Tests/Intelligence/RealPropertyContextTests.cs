using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class RealPropertyContextTests
{
    [Theory]
    [InlineData(null, "QUIET_TITLE", true)]
    [InlineData("LANDLORD_TENANT", null, true)]
    [InlineData("QUIET_TITLE", "quiet_title", true)]
    [InlineData("LANDLORD_TENANT", "QUIET_TITLE", false)]
    public void ConceptSubtypeScopePreservesUnknownAndRejectsKnownMismatch(string? configured, string? selected, bool expected)
        => Assert.Equal(expected, RealPropertyScope.MatchesSubtype(configured, selected));

    [Fact]
    public void EveryRecordAndFieldSurvivesAsSuppliedContext()
    {
        var tenant = Guid.NewGuid(); var matterId = Guid.NewGuid(); var profileId = Guid.NewGuid();
        var records = Enumerable.Range(0, 20).Select(i =>
        {
            var recordId = Guid.NewGuid();
            return new RealPropertyRecordDto { RecordId = recordId, ProfileId = profileId, TenantId = tenant, SectionCode = "TITLE", Title = $"Instrument {i}", SourceReference = $"Source {i}", Values = [new RealPropertyValueDto { RecordId = recordId, TenantId = tenant, FieldCode = "INTEREST_DETAILS", TextValue = $"Full supplied account {i}" }] };
        }).ToList();
        var matter = new DecisionMatterDto(matterId, "Property matter", "REAL_PROPERTY", null, null, null, "OPEN", DateTime.UtcNow, null);
        var profile = new RealPropertyProfileDto { ProfileId = profileId, MatterId = matterId, TenantId = tenant, Summary = "Competing interests", Records = records };
        var snapshot = MatterContextSnapshotBuilder.Build(tenant, "Original question", matter, null, profile);
        Assert.Equal(61, snapshot.RealPropertyProfile.Count);
        Assert.All(snapshot.RealPropertyProfile, f => Assert.Equal(MatterFieldProvenance.Supplied, f.Provenance));
        Assert.Contains("Full supplied account 19", snapshot.ToPromptBlock());
        Assert.Contains("not verified provenance", snapshot.ToPromptBlock());
        Assert.Equal("Original question", snapshot.OriginalQuestion);
        Assert.Contains(snapshot.MaterialFacts(), f => f.Value == "Full supplied account 19");
    }

    [Fact]
    public void ForeignProfileAndForeignChildAreRejected()
    {
        var tenant = Guid.NewGuid(); var id = Guid.NewGuid(); var profileId = Guid.NewGuid();
        var matter = new DecisionMatterDto(id, "Property", "REAL_PROPERTY", null, null, null, "OPEN", DateTime.UtcNow, null);
        var profile = new RealPropertyProfileDto { MatterId = id, ProfileId = profileId, TenantId = Guid.NewGuid() };
        Assert.Throws<InvalidOperationException>(() => MatterContextSnapshotBuilder.Build(tenant, "Question", matter, null, profile));
        profile = profile with { TenantId = tenant, Records = [new RealPropertyRecordDto { ProfileId = profileId, TenantId = Guid.NewGuid(), Title = "Foreign record" }] };
        Assert.Throws<InvalidOperationException>(() => MatterContextSnapshotBuilder.Build(tenant, "Question", matter, null, profile));
    }

    [Fact]
    public void LinkedSourceIdentityRemainsSuppliedAndRequiresIndependentVerification()
    {
        var tenant=Guid.NewGuid(); var matterId=Guid.NewGuid(); var profileId=Guid.NewGuid();
        var versionId=Guid.NewGuid(); var passageId=Guid.NewGuid();
        var matter=new DecisionMatterDto(matterId,"Property","REAL_PROPERTY",null,null,null,"OPEN",DateTime.UtcNow,null);
        var profile=new RealPropertyProfileDto
        {
            ProfileId=profileId,MatterId=matterId,TenantId=tenant,
            Records=[new RealPropertyRecordDto{RecordId=Guid.NewGuid(),ProfileId=profileId,TenantId=tenant,SectionCode="TITLE",Title="Supplied instrument",SourceVersionId=versionId,SourcePassageId=passageId}]
        };
        var snapshot=MatterContextSnapshotBuilder.Build(tenant,"Original question",matter,null,profile);
        Assert.All(snapshot.RealPropertyProfile.Where(f=>f.HasValue),f=>Assert.Equal(MatterFieldProvenance.Supplied,f.Provenance));
        Assert.All(snapshot.RealPropertyProfile.Where(f=>!f.HasValue),f=>Assert.Equal(MatterFieldProvenance.Unknown,f.Provenance));
        Assert.Contains(versionId.ToString(),snapshot.ToPromptBlock());
        Assert.Contains(passageId.ToString(),snapshot.ToPromptBlock());
        Assert.Contains("authenticity and proposition support require independent verification",snapshot.ToPromptBlock());
        Assert.Equal("Original question",snapshot.OriginalQuestion);
    }
}
