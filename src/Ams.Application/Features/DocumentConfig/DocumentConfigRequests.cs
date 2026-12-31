using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.DocumentConfig;

public sealed record CreateDocumentConfigItemRequest(
    Guid TenantId,
    [Required, StringLength(80)] string Kind,
    [Required, StringLength(120)] string Code,
    [Required, StringLength(200)] string Name,
    [StringLength(200)] string? Category,
    [StringLength(500)] string? Description,
    [StringLength(4000)] string? ConfigurationJson,
    int SortOrder);

public sealed record UpdateDocumentConfigItemRequest(
    [Required, StringLength(120)] string Code,
    [Required, StringLength(200)] string Name,
    [StringLength(200)] string? Category,
    [StringLength(500)] string? Description,
    [StringLength(4000)] string? ConfigurationJson,
    bool IsActive,
    int SortOrder);

public sealed record CreateDocumentGroupRequest(
    Guid TenantId,
    [Required, StringLength(120)] string Code,
    [Required, StringLength(200)] string Name,
    [StringLength(200)] string? Category,
    [StringLength(500)] string? Description,
    [StringLength(4000)] string? ConfigurationJson,
    int SortOrder);

public sealed record UpdateDocumentGroupRequest(
    [Required, StringLength(120)] string Code,
    [Required, StringLength(200)] string Name,
    [StringLength(200)] string? Category,
    [StringLength(500)] string? Description,
    [StringLength(4000)] string? ConfigurationJson,
    bool IsActive,
    int SortOrder);
