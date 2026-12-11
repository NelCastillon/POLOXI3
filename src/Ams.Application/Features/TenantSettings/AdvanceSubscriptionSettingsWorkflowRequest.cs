using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.TenantSettings;

public sealed class AdvanceSubscriptionSettingsWorkflowRequest
{
    [StringLength(80)] public string? Stage { get; init; }
    [StringLength(80)] public string? Status { get; init; }
    public Guid? ModifiedByUserId { get; init; }
}
