using System.Text.Json;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Commissions;
using Xunit;

namespace Ams.Application.Tests;

public sealed class TemporalMigrationGuardTests
{
    [Theory]
    [InlineData(typeof(UserDto), "LastLoginDateUtc")]
    [InlineData(typeof(UserDto), "PasswordChangedDateUtc")]
    [InlineData(typeof(UserDto), "LockoutEndDateUtc")]
    [InlineData(typeof(UserDto), "CreatedDateUtc")]
    [InlineData(typeof(UserDto), "ModifiedDateUtc")]
    [InlineData(typeof(TenantDto), "CreatedDateUtc")]
    [InlineData(typeof(AccessReviewCampaignDto), "CreatedDateUtc")]
    [InlineData(typeof(AccessReviewCampaignDto), "ModifiedDateUtc")]
    [InlineData(typeof(AccessReviewItemDto), "ReviewedDateUtc")]
    [InlineData(typeof(AccessReviewItemDto), "CreatedDateUtc")]
    [InlineData(typeof(UserAccessReviewDto), "ReviewedDateUtc")]
    [InlineData(typeof(UserAccessReviewDto), "CreatedDateUtc")]
    [InlineData(typeof(PortalMyAccountDto), "LastPortalPublishUtc")]
    [InlineData(typeof(PortalMyAccountDto), "LastAdminLoginUtc")]
    public void IdentityAuditContracts_RequireOffsetsAndEmitUtc(Type type, string property)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize($"{{\"{property}\":\"2026-03-08T03:30:00\"}}", type));
        var value = JsonSerializer.Deserialize($"{{\"{property}\":\"2026-03-08T03:30:00-04:00\"}}", type)!;
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(value, type));
        Assert.Equal("2026-03-08T07:30:00Z", json.RootElement.GetProperty(property).GetString());
        if (type.GetProperty(property)!.PropertyType == typeof(DateTime?))
            Assert.Null(type.GetProperty(property)!.GetValue(JsonSerializer.Deserialize($"{{\"{property}\":null}}", type)));
    }

    [Fact]
    public void LegacyCalendarContracts_RemainUnshifted()
    {
        var campaign = JsonSerializer.Deserialize<AccessReviewCampaignDto>("{\"StartDateUtc\":\"2026-03-08T00:00:00\",\"EndDateUtc\":\"2026-11-01T00:00:00\"}")!;
        Assert.Equal(DateTimeKind.Unspecified, campaign.StartDateUtc.Kind);
        Assert.Equal(new DateTime(2026, 11, 1), campaign.EndDateUtc);
        var portal = JsonSerializer.Deserialize<PortalMyAccountDto>("{\"RenewalDateUtc\":\"2026-03-08T00:00:00\"}")!;
        Assert.Equal(new DateTime(2026, 3, 8), portal.RenewalDateUtc);
        var review = JsonSerializer.Deserialize<UserAccessReviewDto>("{\"DueByDateUtc\":\"2026-03-08T00:00:00\"}")!;
        Assert.Equal(new DateTime(2026, 3, 8), review.DueByDateUtc);
    }

    [Fact]
    public void CommissionDtoUtcProperties_AllHaveExplicitConverters()
    {
        var properties = typeof(CommissionPlanDto).Assembly.GetTypes()
            .Where(type => type.Namespace == typeof(CommissionPlanDto).Namespace && (type.Name.StartsWith("Commission") || type.Name.StartsWith("CarrierCommission")))
            .SelectMany(type => type.GetProperties())
            .Where(property => property.Name.EndsWith("Utc") && (property.PropertyType == typeof(DateTime) || property.PropertyType == typeof(DateTime?)))
            .ToArray();
        Assert.NotEmpty(properties);
        Assert.All(properties, property => Assert.NotNull(property.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonConverterAttribute), true).SingleOrDefault()));
        var record = JsonSerializer.Deserialize<CommissionReconciliationMatchDto>("{\"MatchedDateUtc\":\"2026-03-08T03:30:00-04:00\",\"ApprovedDateUtc\":null}")!;
        Assert.Equal(new DateTime(2026, 3, 8, 7, 30, 0, DateTimeKind.Utc), record.MatchedDateUtc);
        Assert.Null(record.ApprovedDateUtc);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CommissionReconciliationMatchDto>("{\"MatchedDateUtc\":\"2026-03-08T03:30:00\"}"));
    }

    [Fact]
    public void WebSources_DoNotUseServerLocalConversions()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Ams.Web"));
        var offenders = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".razor") || path.EndsWith(".cs"))
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin"))
            .Where(path => File.ReadAllText(path).Contains(".ToLocalTime(") || File.ReadAllText(path).Contains(".ToUniversalTime("))
            .Select(path => Path.GetRelativePath(root, path)).ToArray();
        Assert.Empty(offenders);
    }

    [Theory]
    [InlineData(typeof(CreateCommissionClawbackRequest), "ApprovedDateUtc")]
    [InlineData(typeof(CreateCommissionPayoutBatchRequest), "ProcessedDateUtc")]
    [InlineData(typeof(CreateCommissionDisputeRequest), "ResolvedDateUtc")]
    [InlineData(typeof(CreateCommissionPayoutRequest), "ProcessedDateUtc")]
    [InlineData(typeof(CreateCommissionPayoutStatementRequest), "IssuedDateUtc")]
    public void CommissionRequests_RequireExplicitTimestampOffsets(Type type, string property)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize($"{{\"{property}\":\"2026-03-08T03:30:00\"}}", type));
        var value = JsonSerializer.Deserialize($"{{\"{property}\":\"2026-03-08T03:30:00-04:00\"}}", type)!;
        Assert.Equal(new DateTime(2026, 3, 8, 7, 30, 0, DateTimeKind.Utc), type.GetProperty(property)!.GetValue(value));
    }

    [Fact]
    public void CommissionResponses_PreserveCalendarDatesAndEmitUtcInstants()
    {
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(new CommissionClawbackDto
        {
            ClawbackDate = new DateOnly(2026, 3, 8),
            CreatedDateUtc = new DateTime(2026, 3, 8, 7, 30, 0)
        }));
        Assert.Equal("2026-03-08", json.RootElement.GetProperty("ClawbackDate").GetString());
        Assert.Equal("2026-03-08T07:30:00Z", json.RootElement.GetProperty("CreatedDateUtc").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("ApprovedDateUtc").ValueKind);
    }
}
