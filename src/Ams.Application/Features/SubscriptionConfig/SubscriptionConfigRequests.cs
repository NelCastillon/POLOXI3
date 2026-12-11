using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.SubscriptionConfig;

public sealed record CreateSubscriptionConfigItemRequest(
    Guid TenantId,
    [Required, StringLength(80)] string Kind,
    [Required, StringLength(80)] string Code,
    [Required, StringLength(200)] string Name,
    [StringLength(120)] string? Category,
    [StringLength(500)] string? Description,
    string? ConfigurationJson,
    int SortOrder);

public sealed record UpdateSubscriptionConfigItemRequest(
    [Required, StringLength(80)] string Code,
    [Required, StringLength(200)] string Name,
    [StringLength(120)] string? Category,
    [StringLength(500)] string? Description,
    string? ConfigurationJson,
    bool IsActive,
    int SortOrder);
