using Legal.Application.Features.Intelligence;
using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class DomainPackStageSliceTests
{
    [Fact]
    public void Discovery_selects_referenced_and_required_sources_without_mutating_pack()
    {
        var evidence = Enumerable.Range(1,343).Select(i => new DecisionDomainPackEvidenceTypeDto($"TYPE_{i}", $"Type {i}", "D", null) { IsRequiredCoverage = i == 2 }).ToArray();
        var pack = new DecisionDomainPackDto(Guid.NewGuid(), "PI", "PI", "PI", null, [], evidence, [new("VP", "Profile", "TYPE_3", null)], []);
        var concept = new DecisionDomainConceptDto(Guid.NewGuid(), "C", "D", "C", null, "F", "S", "VP", null, null, false, false, 1, 1);
        var slice = DomainPackStageSlices.ForDiscovery(pack, [concept], ["type_1"], null);
        Assert.Equal(new[]{"TYPE_1", "TYPE_2", "TYPE_3"}, slice.EvidenceTypes.Select(e => e.EvidenceTypeCode));
        Assert.Equal(343, pack.EvidenceTypes.Count);
        var relation = new DecisionDomainConceptRelationDto(Guid.NewGuid(),"C","OTHER","DEPENDS_ON",null,null,null,null,true,1);
        var metadata = DomainPackStageSlices.ForParents(["EVD_TYPE_1","CPT_C"], [concept], evidence, [relation]);
        Assert.Contains("TYPE_1",metadata);
        Assert.Contains("DEPENDS_ON",metadata);
        Assert.Contains("VP",metadata);
        Assert.DoesNotContain("TYPE_2",metadata);
        Assert.DoesNotContain("TYPE_343",metadata);
    }

    [Fact]
    public void Final_batch_packet_drops_optional_catalog_before_cutting_assigned_source()
    {
        const string prefix="Matter and assignment\n";
        const string source="[passage id | p.1] complete assigned passage";
        var limit=prefix.Length+source.Length;
        Assert.Equal(prefix+source, IntelligenceWide2Service.AssembleAssignedPacket(prefix,source,"optional",limit));
        Assert.Throws<System.ComponentModel.DataAnnotations.ValidationException>(()=>IntelligenceWide2Service.AssembleAssignedPacket(prefix,source,"optional",limit-1));
    }

    [Fact]
    public void Manifest_covers_unvisited_dimensions_and_distinguishes_mixed_results()
    {
        var outcomes = new Dictionary<string,string> { ["A"]=WideProcessingResults.InformationGap, ["B"]=WideProcessingResults.UnprocessedCallCeiling, ["C"]=WideProcessingResults.DeferredAcquisition, ["D"]=WideScopeStatuses.ExcludedByRule, ["E"]=WideProcessingResults.ThinResult };
        var manifest = DomainPackManifestBuilder.Build(["MIXED","EMPTY","HELD","OUT","FAILED"], [("MIXED","A"),("MIXED","B"),("HELD","C"),("OUT","D"),("FAILED","E")], outcomes).ToDictionary(d=>d.DimensionCode);
        Assert.Equal(("PARTIAL",1,1),(manifest["MIXED"].Status,manifest["MIXED"].Processed,manifest["MIXED"].NotAssessed));
        Assert.Equal("NOT_ASSESSED",manifest["EMPTY"].Status);
        Assert.Equal("DEFERRED",manifest["HELD"].Status);
        Assert.Equal("EXCLUDED",manifest["OUT"].Status);
        Assert.Equal("INCOMPLETE",manifest["FAILED"].Status);
    }
}
