using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Common.Dtos;

public sealed record ApproveCampaignRecipientRequest(
    [property: Required] Guid AccountId,
    [property: Required] Guid ContactId,
    Guid? RetentionCaseId);

public sealed class CampaignRecipientDto
{
    public Guid CampaignRecipientId { get; set; }
    public Guid AccountId { get; set; }
    public Guid ContactId { get; set; }
    public Guid? RetentionCaseId { get; set; }
    public string ContactName { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public bool IsApproved { get; set; }
    public bool ConsentEligible { get; set; }
    public bool WithinContactHours { get; set; }
    public bool RecentlyContacted { get; set; }
    public Guid? NotificationId { get; set; }
}

public sealed record ApproveCampaignSegmentRequest([property: Required, MinLength(1), MaxLength(100)] Guid[] ContactIds, bool Renewals);
public sealed record CampaignSegmentPreviewDto(string SegmentName, List<CampaignRecipientDto> Contacts);
public sealed record CampaignPolicyCandidateDto(Guid PolicyId, string PolicyNumber, Guid CampaignRecipientId, string ContactName, string AccountName);
public sealed record CampaignPolicyAttributionRequest(Guid PolicyId, Guid CampaignRecipientId, [property: Required, StringLength(500)] string Evidence);
public sealed record CampaignCommissionDto(string CurrencyCode, decimal Amount);
public sealed class CampaignMeasurementDto
{
    public int TrackedRecipients { get; set; }
    public int EstimatedOpens { get; set; }
    public int UniqueClicks { get; set; }
    public int AttributedPolicies { get; set; }
    public List<CampaignCommissionDto> Commission { get; set; } = [];
}
