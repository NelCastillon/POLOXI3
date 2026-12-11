using Ams.Application.Common.Dtos;

namespace Ams.Application.Features.Leads;

public static class LeadWorkflowUpdate
{
    public static UpdateLeadRequest Create(LeadDto lead, Guid? assignedToUserId, string? stage, Guid? updatedByUserId)
    {
        ArgumentNullException.ThrowIfNull(lead);
        return new UpdateLeadRequest
        {
            LeadId = lead.LeadId,
            AccountName = lead.AccountName,
            LeadTypeCode = lead.LeadTypeCode,
            FirstName = lead.FirstName,
            LastName = lead.LastName,
            Email = lead.Email,
            Phone = lead.Phone,
            InterestedService = lead.InterestedService,
            AnnualRevenue = lead.AnnualRevenue,
            Score = lead.Score,
            PriorityCode = lead.PriorityCode,
            SourceCode = lead.SourceCode,
            NurturingStageCode = stage ?? lead.NurturingStageCode,
            QualifiedDate = lead.QualifiedDate,
            AccountId = lead.AccountId,
            AssignedToUserId = assignedToUserId,
            UpdatedByUserId = updatedByUserId
        };
    }
}
