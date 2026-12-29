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
