using System.Reflection;
using Legal.Application.Features.Intelligence;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class Wide2CandidateLandscapeGroundingTests
{
    [Fact]
    public void Context_preserves_passages_source_metadata_and_verification_boundaries()
    {
        var version=Guid.NewGuid();
        var passage=new string('x',450)+" case-specific passage";
        var evidence=new PoloxiEvidenceDto(Guid.NewGuid(),Guid.NewGuid(),"DOCUMENT",Guid.NewGuid(),"LEGAL_MATTER","Medical record",passage,null,1m,1,["Injury"])
        {
            LegalDocumentFileName="medical.pdf",
            LegalDocumentVersionId=version
        };
        var authority=new WideExternalKnowledgeSnippet("duty","Example statute section 10","https://example.test/statute",passage,0.8m,DateTime.UtcNow)
        {
            AuthorityKind="Statute",
            AuthorityIdentityVerified=false,
            PropositionSupportStatus="UNVERIFIED",
            Jurisdiction="Example jurisdiction",
            SourceProvider="Example provider",
            SourceVersion="2024"
        };
        var method=typeof(IntelligenceWide2Service).GetMethod("BuildCandidateLandscapeContext",BindingFlags.NonPublic|BindingFlags.Static)!;
        var context=(string)method.Invoke(null,[new WideSearchRequest(Guid.Empty,Guid.Empty,"Assess the claim"),"run",Array.Empty<WideCandidateDto>(),null,"INTERPRETIVE",null,new WideEntropyResult(0m,0m,0m,0),new[]{evidence},new[]{authority},Array.Empty<WideInterpretiveResultDto>(),string.Empty])!;

        Assert.Contains("case-specific passage",context);
        Assert.Contains("documentFile=medical.pdf",context);
        Assert.Contains($"documentVersionId={version}",context);
        Assert.Contains("Example statute section 10",context);
        Assert.Contains("sourceReference=https://example.test/statute",context);
        Assert.Contains("sourceVersion=2024",context);
        Assert.Contains("identityVerified=NO | supportStatus=UNVERIFIED",context);
        Assert.Contains("admission or relevance does not establish authentication",context);
        Assert.Contains("An unverified authority is a research lead, not established law",context);
        Assert.Contains("give a page, pinpoint, document version, or citation only when actually provided",context);
    }

    [Fact]
    public void Fallback_uses_current_evidence_without_claiming_topic_match_proves_support()
    {
        var service=new IntelligenceWide2Service(null!,null!,null!,null!,null!,null!,null!,null!,null!,null!,null!,null!);
        var candidates=new[]
        {
            new WideCandidateDto(Guid.NewGuid(),1,"Medical claim",null,0.75m,[new WideCandidateBranchScoreDto("Medical",0.8m)]),
            new WideCandidateDto(Guid.NewGuid(),2,"Alternative",null,0.75m,[new WideCandidateBranchScoreDto("Medical",0.8m)])
        };
        var evidence=new PoloxiEvidenceDto(Guid.NewGuid(),Guid.NewGuid(),"DOCUMENT",Guid.NewGuid(),"LEGAL_MATTER","Medical record","Specific treatment passage",null,1m,1,["Medical"]);
        var method=typeof(IntelligenceWide2Service).GetMethod("BuildDeterministicLandscape",BindingFlags.NonPublic|BindingFlags.Instance)!;
        var landscape=(WideCandidateLandscapeDto)method.Invoke(service,["run",candidates,"COMPETED",Array.Empty<WideInterpretiveResultDto>(),new[]{evidence},null,new WideEntropyResult(0m,0m,0m,0)])!;
        var narrative=landscape.Candidates.First();

        Assert.Contains("Medical record",narrative.FullAnalysis!.EvidenceAndAuthorityPosition);
        Assert.Contains("Specific treatment passage",narrative.FullAnalysis.EvidenceAndAuthorityPosition);
        Assert.Contains("relationship to this outcome requires review",narrative.FullAnalysis.EvidenceAndAuthorityPosition);
        Assert.Contains("0-point difference",narrative.FullAnalysis.ComparisonWithStrongestAlternative);
        Assert.DoesNotContain("stronger evidence",narrative.FullAnalysis.ComparisonWithStrongestAlternative);
        Assert.Contains("does not calculate a flip point",narrative.FullAnalysis.WhatCouldChangePosition);
    }
}
