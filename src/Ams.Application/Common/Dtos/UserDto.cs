using System.Text.Json.Serialization;
using Ams.Application.Common.Time;

namespace Ams.Application.Common.Dtos;

public sealed class UserDto
{
    public Guid UserId { get; set; }
    public Guid TenantId { get; set; }
    public Guid? BranchId { get; set; }
    public string? UserNumber { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string UserTypeCode { get; set; } = string.Empty;
    public string StatusCode { get; set; } = string.Empty;
    public string? Region { get; set; }
    public bool MfaEnabled { get; set; }
    [JsonConverter(typeof(NullableStoredUtcJsonConverter))]
    public DateTime? LastLoginDateUtc { get; set; }
    public string? PhoneNumber { get; set; }
    public string? TimeZoneCode { get; set; }
    public string? LocaleCode { get; set; }
    public Guid? DepartmentId { get; set; }
    public string? Department { get; set; }
    public Guid? JobTitleId { get; set; }
    public string? JobTitle { get; set; }
    [JsonConverter(typeof(NullableStoredUtcJsonConverter))]
    public DateTime? PasswordChangedDateUtc { get; set; }
    public bool IsLockedOut { get; set; }
    [JsonConverter(typeof(NullableStoredUtcJsonConverter))]
    public DateTime? LockoutEndDateUtc { get; set; }
    public int FailedLoginAttempts { get; set; }
    public int AssignedRoleCount { get; set; }
    public string? AssignedRoleNames { get; set; }
    public string? AssignedRoleCodes { get; set; }
    [JsonConverter(typeof(StoredUtcJsonConverter))]
    public DateTime CreatedDateUtc { get; set; }
    [JsonConverter(typeof(NullableStoredUtcJsonConverter))]
    public DateTime? ModifiedDateUtc { get; set; }
}
