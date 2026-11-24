using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class EvidenceAnalysisTests
{
    private static readonly Guid Passage = Guid.NewGuid();
    private static readonly EvidenceAnalysisSource Source = new(Passage, Guid.NewGuid(), "record.pdf", new string('a', 64), 3, null, "Patient denies prior pain. Later reports prior symptoms.");

    [Fact]
    public void ExactQuotesRetainSourceIdentityAndLocators()
    {
        var json = JsonSerializer.Serialize(new { claims = new[] { new { analysis = "The accounts differ.", citations = new[] { new { passageId = Passage, quote = "Patient denies prior pain." } } } }, reviewQuestions = new[] { "Obtain the earlier record?" } });
        var result = EvidenceAnalysisService.ValidateOutput(json, [Source], "offline-test");
        Assert.Single(result.Claims);
        Assert.Equal(Source, Assert.Single(result.Sources));
        Assert.Equal("offline-test", result.CorrelationId);
    }

    [Theory]
    [InlineData("{\"claims\":[{\"analysis\":\"Claim\",\"citations\":[]}],\"reviewQuestions\":[]}")]
    [InlineData("{\"claims\":[null],\"reviewQuestions\":[]}")]
    [InlineData("{\"claims\":[],\"reviewQuestions\":[null]}")]
    [InlineData("not JSON")]
    [InlineData("null")]
    public void InvalidAttributedOutputStopsRatherThanDegrading(string json)
        => Assert.Throws<ValidationException>(() => EvidenceAnalysisService.ValidateOutput(json, [Source], "offline-test"));

    [Theory]
    [InlineData("patient denies prior pain.")]
    [InlineData("Patient ... prior pain.")]
    [InlineData("Fabricated quote")]
    public void AlteredQuotesCannotEarnAttribution(string quote)
    {
        var json = JsonSerializer.Serialize(new { claims = new[] { new { analysis = "Claim", citations = new[] { new { passageId = Passage, quote } } } }, reviewQuestions = Array.Empty<string>() });
        Assert.Throws<ValidationException>(() => EvidenceAnalysisService.ValidateOutput(json, [Source], "offline-test"));
    }

    [Fact]
    public void UnknownPassageCannotBeCited()
    {
        var json = JsonSerializer.Serialize(new { claims = new[] { new { analysis = "Claim", citations = new[] { new { passageId = Guid.NewGuid(), quote = Source.Text } } } }, reviewQuestions = Array.Empty<string>() });
        Assert.Throws<ValidationException>(() => EvidenceAnalysisService.ValidateOutput(json, [Source], "offline-test"));
    }

    [Fact]
    public void EmptyScopeCannotInvokeAnalysis()
    {
        var request = new EvidenceAnalysisRequest("What differs?", []);
        Assert.Throws<ValidationException>(() => Validator.ValidateObject(request, new ValidationContext(request), true));
    }
}
