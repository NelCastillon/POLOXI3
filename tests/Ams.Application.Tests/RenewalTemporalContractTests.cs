using System.Text.Json;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Commissions;
using Ams.Application.Features.TenantSettings;
using Xunit;

namespace Ams.Application.Tests;

public sealed class RenewalTemporalContractTests
{
    [Fact]
    public void WorkflowAndCommissionDeadlines_RequireOffsetsAndPreserveNull()
    {
        const string offset = "{\"DueDateUtc\":\"2026-03-08T03:30:00-04:00\"}";
        var expected = new DateTime(2026, 3, 8, 7, 30, 0, DateTimeKind.Utc);
        Assert.Equal(expected, JsonSerializer.Deserialize<CreateTenantSettingsWorkflowItemRequest>(offset)!.DueDateUtc);
        Assert.Equal(expected, JsonSerializer.Deserialize<UpdateTenantSettingsWorkflowItemRequest>(offset)!.DueDateUtc);
        Assert.Equal(expected, JsonSerializer.Deserialize<UpdateCommissionExceptionRequest>(offset)!.DueDateUtc);
        Assert.Null(JsonSerializer.Deserialize<CommissionExceptionDto>("{\"DueDateUtc\":null}")!.DueDateUtc);
        const string missingOffset = "{\"DueDateUtc\":\"2026-03-08T03:30:00\"}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CreateTenantSettingsWorkflowItemRequest>(missingOffset));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CreateCommissionExceptionRequest>(missingOffset));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(new TenantSettingsWorkflowItemDto { CreatedDateUtc = DateTime.SpecifyKind(expected, DateTimeKind.Unspecified) }));
        Assert.Equal("2026-03-08T07:30:00Z", json.RootElement.GetProperty("CreatedDateUtc").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("ModifiedDateUtc").ValueKind);
    }

    [Fact]
    public void RenewalInstants_AreExplicitUtcAndCalendarDatesRemainUnshifted()
    {
        var value = new RenewalRetentionDetailDto
        {
            Case = new() { InitiatedDateUtc = new DateTime(2026, 3, 8, 7, 30, 0), ExpirationDate = new DateTime(2026, 3, 10), NextActionDueDate = new DateTime(2026, 3, 15) },
            Activities = [new() { ActivityDateUtc = new DateTime(2026, 3, 8, 7, 30, 0) }],
            Offers = [new() { PresentedDateUtc = new DateTime(2026, 3, 8, 7, 30, 0) }]
        };
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(value));
        Assert.Equal("2026-03-08T07:30:00Z", json.RootElement.GetProperty("Case").GetProperty("InitiatedDateUtc").GetString());
        Assert.Equal("2026-03-10T00:00:00", json.RootElement.GetProperty("Case").GetProperty("ExpirationDate").GetString());
        Assert.Equal("2026-03-15T00:00:00", json.RootElement.GetProperty("Case").GetProperty("NextActionDueDate").GetString());
        Assert.Equal("2026-03-08T07:30:00Z", json.RootElement.GetProperty("Activities")[0].GetProperty("ActivityDateUtc").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("Offers")[0].GetProperty("AcceptedDateUtc").ValueKind);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RenewalRetentionActivityDto>("{\"ActivityDateUtc\":\"2026-03-08T07:30:00\"}"));
    }
}
