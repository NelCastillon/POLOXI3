namespace Ams.Application.Common.Dtos;

public sealed class PolicyRegisterDto
{
    public Guid PolicyId { get; set; }
    public Guid? SubmissionId { get; set; }
    public Guid? QuoteId { get; set; }
    public string? SubmissionNumber { get; set; }
    public string? QuoteNumber { get; set; }
    public Guid? PolicyTermId { get; set; }
    public string? PolicyType { get; set; }
    public string? PolicyForm { get; set; }
    public string? BillingPlanCode { get; set; }
    public string? AccountManagerName { get; set; }
    public Guid? RetentionCaseId { get; set; }
    public Guid TenantId { get; set; }
    public Guid AccountId { get; set; }
    public string AccountName { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty;
    public Guid CarrierId { get; set; }
    public string CarrierName { get; set; } = string.Empty;
    public string PolicyNumber { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string IssueStatus { get; set; } = string.Empty;
    public string CoverageStatus { get; set; } = string.Empty;
    public string LineOfBusiness { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public decimal AnnualPremium { get; set; }
    public decimal? WrittenPremium { get; set; }
    public DateTime EffectiveDate { get; set; }
    public DateTime ExpirationDate { get; set; }
    public DateTime BoundDateUtc { get; set; }
    public DateTime? IssuedDateUtc { get; set; }
    public string PolicySourceCode { get; set; } = string.Empty;
    public string PolicySourceName { get; set; } = string.Empty;
    public string? PolicySourceReason { get; set; }
    public string? PolicySourceNotes { get; set; }
    public Guid? PolicyBindTransactionId { get; set; }
    public string BindStatusCode { get; set; } = string.Empty;
    public string BindStatusName { get; set; } = string.Empty;
    public Guid? AssignedToUserId { get; set; }
    public string? AssignedToUserName { get; set; }
    public string ProducerName { get; set; } = string.Empty;
    public string CsrName { get; set; } = string.Empty;
    public string Branch { get; set; } = string.Empty;
    public int DocumentCount { get; set; }
    public int ActivityCount { get; set; }
    public int EndorsementCount { get; set; }
    public string RenewalStage { get; set; } = string.Empty;
    public string LastAction { get; set; } = string.Empty;
}
