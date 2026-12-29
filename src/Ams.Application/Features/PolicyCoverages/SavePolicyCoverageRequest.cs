using System.ComponentModel.DataAnnotations;
using Ams.Application.Common.Dtos;

namespace Ams.Application.Features.PolicyCoverages;

public sealed class SavePolicyCoverageRequest : IValidatableObject
{
    [Required] public Guid TenantId { get; set; }
    [Required] public Guid PolicyId { get; set; }
    public CreatePolicyCoverageDetailRequest? Create { get; set; }
    public UpdatePolicyCoverageDetailRequest? Update { get; set; }
    public PolicyCoverageDetailDto? ExpectedCoverage { get; set; }
    [Required] public List<CreatePolicyCoverageFieldRequest> CreateFields { get; set; } = [];
    [Required] public List<UpdatePolicyCoverageFieldRequest> UpdateFields { get; set; } = [];
    [Required] public List<Guid> DeleteFieldIds { get; set; } = [];
    public bool ConfirmFieldRemoval { get; set; }
    public Guid? UserId { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (TenantId == Guid.Empty || PolicyId == Guid.Empty)
            yield return new("A tenant and policy are required.");
        if ((Create is null) == (Update is null))
            yield return new("Supply either a create or update request.");
        if (Update is not null && (Update.CoverageDetailId == Guid.Empty || ExpectedCoverage is null))
            yield return new("An update requires the original coverage snapshot.");
        if (Create is not null && (Create.TenantId != TenantId || Create.PolicyId != PolicyId))
            yield return new("Coverage must belong to the requested tenant and policy.");
        if (Update is not null && Update.TenantId != TenantId)
            yield return new("Coverage must belong to the requested tenant.");
        if (DeleteFieldIds?.Count > 0 && !ConfirmFieldRemoval)
            yield return new("Confirm removal of stored coverage fields.");
        if (Create is not null && (CreateFields?.Count > 0 || UpdateFields?.Count > 0 || DeleteFieldIds?.Count > 0))
            yield return new("Supply new coverage fields in the create request.");
    }
}
