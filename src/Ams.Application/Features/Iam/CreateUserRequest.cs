using Ams.Application.Common.Validation;
using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Iam;

public sealed class CreateUserRequest
{
    public Guid TenantId { get; set; }
    public Guid? BranchId { get; set; }
    public string? UserNumber { get; set; }
    [Required, StringLength(100)] public string UserName { get; set; } = string.Empty;
    [Required, EmailAddress, StringLength(254)] public string Email { get; set; } = string.Empty;
    [Required, StringLength(300)] public string FullName { get; set; } = string.Empty;
    [StringLength(200)] public string? DisplayName { get; set; }
    [Required, StringLength(30)] public string UserTypeCode { get; set; } = "Internal";
    public string StatusCode { get; set; } = "Active";
    [AmsPhone, StringLength(50)]
    public string? PhoneNumber { get; set; }
    public Guid? DepartmentId { get; set; }
    public string? Department { get; set; }
    public string? Region { get; set; }
    public Guid? JobTitleId { get; set; }
    public string? JobTitle { get; set; }
    [StringLength(100)] public string? TimeZoneCode { get; set; }
    [StringLength(20)] public string? LocaleCode { get; set; }
    public bool MfaRequired { get; set; }
    public Guid? CreatedByUserId { get; set; }
}
