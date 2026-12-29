using Ams.Application.Common.Validation;
using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Iam;

public sealed class UpdateUserRequest
{
    public Guid UserId { get; set; }
    [Required, StringLength(300)] public string FullName { get; set; } = string.Empty;
    [StringLength(200)] public string? DisplayName { get; set; }
    [AmsPhone, StringLength(50)]
    public string? PhoneNumber { get; set; }
    public Guid? DepartmentId { get; set; }
    public Guid? BranchId { get; set; }
    public bool UpdateBranch { get; set; }
    public string? Department { get; set; }
    public string? Region { get; set; }
    public Guid? JobTitleId { get; set; }
    public string? JobTitle { get; set; }
    [StringLength(100)] public string? TimeZoneCode { get; set; }
    [StringLength(20)] public string? LocaleCode { get; set; }
    public bool? MfaRequired { get; set; }
    public Guid? ModifiedByUserId { get; set; }
}
