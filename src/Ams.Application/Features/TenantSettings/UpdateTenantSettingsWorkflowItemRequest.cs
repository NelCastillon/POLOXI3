using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Ams.Application.Common.Time;

namespace Ams.Application.Features.TenantSettings;

public sealed class UpdateTenantSettingsWorkflowItemRequest
{
    [Required, MaxLength(200)]
    public string Title { get; init; } = string.Empty;

    [Required, MaxLength(1000)]
    public string Description { get; init; } = string.Empty;

    [Required, MaxLength(100)]
    public string Category { get; init; } = string.Empty;

    [Required, MaxLength(80)]
    public string Stage { get; init; } = string.Empty;

    [Required, MaxLength(80)]
    public string Status { get; init; } = string.Empty;

    [Required, MaxLength(40)]
    public string Priority { get; init; } = string.Empty;

    [Required, MaxLength(200)]
    public string OwnerName { get; init; } = string.Empty;

    [JsonConverter(typeof(NullableStoredUtcJsonConverter))]
    public DateTime? DueDateUtc { get; init; }

    [Required, MaxLength(40)]
    public string RiskCode { get; init; } = string.Empty;

    [Required, MaxLength(120)]
    public string ControlCode { get; init; } = string.Empty;

    public int SortOrder { get; init; }
    public Guid? ModifiedByUserId { get; init; }
}
