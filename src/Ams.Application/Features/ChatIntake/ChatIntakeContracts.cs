using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.ChatIntake;

public sealed record ChatIntakeStartRequest
{
    public ChatIntakeStartRequest() : this(string.Empty) { }
    public ChatIntakeStartRequest(string InputKind, Guid? AccountId = null, Guid? OpportunityId = null)
        => (this.InputKind, this.AccountId, this.OpportunityId) = (InputKind, AccountId, OpportunityId);

    [Required, StringLength(50)] public string InputKind { get; init; }
    public Guid? AccountId { get; init; }
    public Guid? OpportunityId { get; init; }
}
public sealed record ChatIntakeAnalyzeRequest
{
    public ChatIntakeAnalyzeRequest() : this(string.Empty, 0) { }
    public ChatIntakeAnalyzeRequest(string Message, int ExpectedVersion)
        => (this.Message, this.ExpectedVersion) = (Message, ExpectedVersion);

    [Required, StringLength(16000, MinimumLength = 2)] public string Message { get; init; }
    [Range(0, int.MaxValue)] public int ExpectedVersion { get; init; }
}
public sealed record ChatIntakeDecisions
{
    public ChatIntakeDecisions() : this(null, null, null, false, false, false, 0) { }
    public ChatIntakeDecisions(Guid? AccountId, Guid? OpportunityId, Guid? PolicyId, bool CreateNewAccount, bool CreateNewOpportunity, bool SeparateSubmission, int ExpectedVersion)
        => (this.AccountId, this.OpportunityId, this.PolicyId, this.CreateNewAccount, this.CreateNewOpportunity, this.SeparateSubmission, this.ExpectedVersion)
            = (AccountId, OpportunityId, PolicyId, CreateNewAccount, CreateNewOpportunity, SeparateSubmission, ExpectedVersion);

    public Guid? AccountId { get; init; }
    public Guid? OpportunityId { get; init; }
    public Guid? PolicyId { get; init; }
    public bool CreateNewAccount { get; init; }
    public bool CreateNewOpportunity { get; init; }
    public bool SeparateSubmission { get; init; }
    [Range(0, int.MaxValue)] public int ExpectedVersion { get; init; }
}
public sealed record ChatIntakeCreateRequest
{
    public ChatIntakeCreateRequest() : this(0, Guid.Empty) { }
    public ChatIntakeCreateRequest(int ApprovedVersion, Guid CreationRequestId)
        => (this.ApprovedVersion, this.CreationRequestId) = (ApprovedVersion, CreationRequestId);

    [Range(1, int.MaxValue)] public int ApprovedVersion { get; init; }
    public Guid CreationRequestId { get; init; }
}
public sealed class ChatIntakeFacts
{
    [StringLength(200)] public string? BusinessName { get; set; }
    [StringLength(50)] public string? TransactionTypeCode { get; set; }
    public DateTime? EffectiveDate { get; set; }
    [StringLength(2, MinimumLength = 2)] public string? State { get; set; }
    [EmailAddress, StringLength(200)] public string? Email { get; set; }
    [StringLength(50)] public string? Phone { get; set; }
    [Range(0, 999999999999)] public decimal? EstimatedPremium { get; set; }
    [StringLength(50)] public string? PolicyNumber { get; set; }
    [StringLength(200)] public string? ProducerName { get; set; }
    public List<string> LinesOfBusiness { get; set; } = [];
    [StringLength(1000)] public string? Notes { get; set; }
    public List<string> UnresolvedInstructions { get; set; } = [];
    public List<ChatIntakeProvenance> Provenance { get; set; } = [];
}
public sealed record ChatIntakeProvenance(string Field, string SourceQuote, string? SourceDate, string? Speaker);
public sealed record ChatIntakeCandidate(Guid Id, string Label, string Detail);
public sealed record ChatIntakeOption(string OptionGroup, string OptionCode, string DisplayName);
public sealed record ChatIntakeMessage(Guid ChatIntakeMessageId, int DraftVersion, string RoleCode, string Content, DateTime CreatedDateUtc);
public sealed class ChatIntakeResolution
{
    public Guid? AccountId { get; set; }
    public Guid? OpportunityId { get; set; }
    public Guid? PolicyId { get; set; }
    public bool CreateNewAccount { get; set; }
    public bool CreateNewOpportunity { get; set; }
    public bool SeparateSubmission { get; set; }
    public List<Guid> LobIds { get; set; } = [];
    public List<ChatIntakeCandidate> Accounts { get; set; } = [];
    public List<ChatIntakeCandidate> Opportunities { get; set; } = [];
    public List<ChatIntakeCandidate> Policies { get; set; } = [];
    public List<ChatIntakeCandidate> Duplicates { get; set; } = [];
    public List<string> Blockers { get; set; } = [];
    public string? AmbiguityExplanation { get; set; }
    public bool CanCreate => Blockers.Count == 0;
}
public sealed class ChatIntakeDraft
{
    public Guid ChatIntakeDraftId { get; set; }
    public Guid TenantId { get; set; }
    public Guid OwnerUserId { get; set; }
    public string InputKind { get; set; } = string.Empty;
    public int Version { get; set; }
    public string DraftJson { get; set; } = "{}";
    public string ResolutionJson { get; set; } = "{}";
    public Guid? ContextAccountId { get; set; }
    public Guid? ContextOpportunityId { get; set; }
    public Guid? SubmissionId { get; set; }
    public Guid? OpportunityId { get; set; }
    public Guid? CreationRequestId { get; set; }
    public int? ApprovedVersion { get; set; }
    public DateTime CreatedDateUtc { get; set; }
    public List<ChatIntakeMessage> Messages { get; set; } = [];
    public ChatIntakeFacts Facts { get; set; } = new();
    public ChatIntakeResolution Resolution { get; set; } = new();
}
public sealed record ChatIntakePrompt(string SystemPrompt, string OutputSchemaJson);
public sealed record ChatIntakeCreated(Guid SubmissionId, Guid OpportunityId, bool AlreadyCreated);
public sealed record ChatWorkflowDispatch(Guid TenantId, Guid SubmissionId, Guid ActorUserId);
