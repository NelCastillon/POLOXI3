using System.ComponentModel.DataAnnotations;
using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class EvidenceWorkspacePolicyTests
{
    [Theory]
    [InlineData(0, 5, "First", true)]
    [InlineData(0, 5, "first", false)]
    [InlineData(-1, 5, "First", false)]
    [InlineData(0, 99, "First", false)]
    [InlineData(5, 5, "", false)]
    public void ExcerptsRequireExactImmutableOffsets(int start, int end, string quote, bool expected)
        => Assert.Equal(expected, EvidenceWorkspacePolicy.IsExactExcerpt("First statement.", start, end, quote));

    [Fact]
    public void RestrictedSourceRequiresExplicitAccess()
    {
        var actor = Guid.NewGuid();
        var handling = new EvidenceDocumentReviewRequest { IsRestricted = true };
        Assert.False(EvidenceWorkspacePolicy.CanRead(handling, actor, Guid.NewGuid(), false));
        Assert.True(EvidenceWorkspacePolicy.CanRead(handling, actor, actor, false));
        Assert.True(EvidenceWorkspacePolicy.CanRead(handling, actor, null, true));
        handling.AssignedToUserId = actor;
        Assert.True(EvidenceWorkspacePolicy.CanRead(handling, actor, null, false));
    }

    [Fact]
    public void ExportRequiresApprovalAndNoUnresolvedPrivilegeOrRedaction()
    {
        Assert.False(EvidenceWorkspacePolicy.CanExport(null));
        var handling = new EvidenceDocumentReviewRequest();
        Assert.False(EvidenceWorkspacePolicy.CanExport(handling));
        handling.AllowExport = true;
        Assert.True(EvidenceWorkspacePolicy.CanExport(handling));
        handling.NeedsRedaction = true;
        Assert.False(EvidenceWorkspacePolicy.CanExport(handling));
        handling.NeedsRedaction = false; handling.IsPotentialPrivilege = true;
        Assert.False(EvidenceWorkspacePolicy.CanExport(handling));
    }

    [Fact]
    public void HumanReviewCannotPromoteSpanlessCoreEvidence()
    {
        var review = new EvidencePassageReviewRequest { ReviewCode = "CONFIRMED", CorrectedText = "Attorney correction" };
        Assert.Equal("CONFIRMED", review.ReviewCode);
        Assert.False(LegalEvidenceAdmissionPolicy.IsAdmissible(Guid.NewGuid(), new HashSet<Guid>()));
        Assert.False(LegalEvidenceAdmissionPolicy.CanBePromoted(LegalEvidenceStates.Invalidated));
    }

    [Fact]
    public void InvalidSourceAndEmptySpanFailValidation()
    {
        var request = new EvidencePassageReviewRequest();
        var results = new List<ValidationResult>();
        Assert.False(Validator.TryValidateObject(request, new ValidationContext(request), results, true));
        Assert.NotEmpty(results);
    }

    [Fact]
    public void PacketStopsWhenAnySourceIsUnavailable()
    {
        var packet = new EvidencePacketDto(Guid.NewGuid(), "Reviewed packet", "DEPOSITION", null,
            [new(Guid.NewGuid(), Guid.NewGuid(), null, 0, null)]);
        Assert.Throws<InvalidOperationException>(() => EvidenceWorkspacePolicy.RenderPacket(packet, new Dictionary<Guid, EvidencePassageReviewDto>()));
    }

    [Fact]
    public void ExportEncodesQuotesAndNeverInventsMissingPage()
    {
        var id = Guid.NewGuid();
        var source = new EvidencePassageReviewDto { PassageReviewId = id, FileName = "record.pdf", VersionNumber = 2, SourceVersionHash = new string('a', 64), Review = new() { QuotedText = "<script>alert(1)</script>", Assessment = "<b>assessment</b>" } };
        var packet = new EvidencePacketDto(Guid.NewGuid(), "<script>title</script>", "MOTION", null, [new(Guid.NewGuid(), id, null, 0, null)]);
        var html = EvidenceWorkspacePolicy.RenderPacket(packet, new Dictionary<Guid, EvidencePassageReviewDto> { [id] = source });
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("&lt;b&gt;assessment&lt;/b&gt;", html);
        Assert.DoesNotContain("PDF p.", EvidenceWorkspacePolicy.Citation(source));
        Assert.Contains(source.SourceVersionHash, html);
    }

    [Theory]
    [InlineData(0, 50)]
    [InlineData(1, 101)]
    [InlineData(1, 0)]
    public void SearchPagingMustBeBounded(int page, int size)
    {
        var request = new EvidenceSearchRequest("source", PageNumber: page, PageSize: size);
        Assert.Throws<ValidationException>(() => Validator.ValidateObject(request, new ValidationContext(request), true));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void SearchRequiresNonblankText(string? text)
    {
        var request = new EvidenceSearchRequest(text!);
        Assert.Throws<ValidationException>(() => Validator.ValidateObject(request, new ValidationContext(request), true));
    }

    [Fact]
    public void SearchRejectsOversizedTextAndEmptyDocumentIdentifiers()
    {
        var oversized = new EvidenceSearchRequest(new string('x', 501));
        Assert.Throws<ValidationException>(() => Validator.ValidateObject(oversized, new ValidationContext(oversized), true));
        var invalidScope = new EvidenceSearchRequest("source", [Guid.Empty]);
        Assert.Throws<ValidationException>(() => Validator.ValidateObject(invalidScope, new ValidationContext(invalidScope), true));
    }
}
