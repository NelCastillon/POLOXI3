using Ams.Application.Features.DocumentIntake;
using Xunit;

namespace Ams.Application.Tests;

public sealed class DocumentIntakePromotionRequirementsTests
{
    [Fact]
    public void MissingCaptureRequirementsAreAllReported()
    {
        var blockers = DocumentIntakePromotionRequirements.Evaluate([], "[]");
        Assert.Contains("A reviewed business name is required.", blockers);
        Assert.Contains("A reviewed line of business is required.", blockers);
        Assert.Equal(2, blockers.Count);
    }

    [Theory]
    [InlineData("submission.email", "customer@example.com")]
    [InlineData("submission.phone", "2125550100")]
    [InlineData("submission.requestedEffectiveDate", "2026-10-01")]
    [InlineData("submission.estimatedPremium", "1250.00")]
    [InlineData("submission.state", "NY")]
    public void ConfiguredRequirementNeedsReviewedValue(string path, string value)
    {
        var configuration = System.Text.Json.JsonSerializer.Serialize(new[] { path });
        var baseline = Baseline();
        Assert.NotEmpty(DocumentIntakePromotionRequirements.Evaluate(baseline, configuration));
        Assert.NotEmpty(DocumentIntakePromotionRequirements.Evaluate([.. baseline, Field(path, value, "PENDING")], configuration));
        Assert.NotEmpty(DocumentIntakePromotionRequirements.Evaluate([.. baseline, Field(path, value, "REJECTED")], configuration));
        Assert.Empty(DocumentIntakePromotionRequirements.Evaluate([.. baseline, Field(path, value)], configuration));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("not-json")]
    [InlineData("[\"submission.unknown\"]")]
    [InlineData("[null]")]
    public void InvalidConfigurationFailsClosed(string configuration)
        => Assert.NotEmpty(DocumentIntakePromotionRequirements.Evaluate(Baseline(), configuration));

    [Fact]
    public void InvalidReviewedValuesAndDuplicateFieldsBlockPromotion()
    {
        Assert.NotEmpty(DocumentIntakePromotionRequirements.Evaluate([.. Baseline(), Field("submission.requestedEffectiveDate", "bad-date")], "[]"));
        Assert.NotEmpty(DocumentIntakePromotionRequirements.Evaluate([.. Baseline(), Field("submission.estimatedPremium", "-1")], "[]"));
        Assert.NotEmpty(DocumentIntakePromotionRequirements.Evaluate([.. Baseline(), Field("submission.businessName", "Duplicate")], "[]"));
        Assert.NotEmpty(DocumentIntakePromotionRequirements.Evaluate([Field("submission.businessName", new string('a', 201)), Field("submission.lineOfBusiness", "General Liability")], "[]"));
    }

    [Fact]
    public void OptionalAbsentFieldsDoNotBlockAndNormalizedApprovedValuesAreAccepted()
    {
        var fields = Baseline();
        fields[0] = fields[0] with { ReviewedValue = null, NormalizedValue = "Verified company" };
        Assert.Empty(DocumentIntakePromotionRequirements.Evaluate(fields, "[]"));
    }

    private static DocumentIntakeDraftFieldDto[] Baseline() => [Field("submission.businessName", "Verified company"), Field("submission.lineOfBusiness", "General Liability")];

    private static DocumentIntakeDraftFieldDto Field(string path, string value, string status = "APPROVED")
        => new(Guid.NewGuid(), "SUBMISSION", "primary", path, value, value, value, "STRING", 1m, null, null, null, null, "MAPPED", status, new byte[8]);
}
