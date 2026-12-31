using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Iam;

public sealed class AssignUserScopeRequest
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Guid? ReplacesUserScopeId { get; set; }
    [Required, StringLength(100)]
    public string ScopeTypeCode { get; set; } = string.Empty;
    [Required, StringLength(500)]
    public string ScopeValue { get; set; } = string.Empty;
    public DateTime? ExpiresDateUtc { get; set; }
    public Guid? GrantedByUserId { get; set; }
}
