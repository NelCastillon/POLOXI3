using System.ComponentModel.DataAnnotations;
using Ams.Application.Common.Validation;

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
public sealed record ChatIntakeModelOption(Guid ModelDeploymentId, string DisplayName, string ModelCode, bool IsDefault);
public sealed record ChatIntakeAnalyzeRequest : IValidatableObject
{
    public ChatIntakeAnalyzeRequest() : this(string.Empty, 0) { }
    public ChatIntakeAnalyzeRequest(string Message, int ExpectedVersion, Guid? ModelDeploymentId = null)
        => (this.Message, this.ExpectedVersion, this.ModelDeploymentId) = (Message, ExpectedVersion, ModelDeploymentId);

    [Required, StringLength(16000, MinimumLength = 2)] public string Message { get; init; }
    [Range(0, int.MaxValue)] public int ExpectedVersion { get; init; }
    public Guid? ModelDeploymentId { get; init; }
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ModelDeploymentId == Guid.Empty) yield return new("Select an available model or use the configured default.", [nameof(ModelDeploymentId)]);
    }
}
public sealed record ChatIntakeDecisions
{
    public ChatIntakeInlineReview? InlineReview { get; init; }
    public List<string> ResolvedInstructions { get; init; } = [];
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
public sealed class ChatIntakeInlineReview
{
    [Required, StringLength(200)] public string BusinessName { get; set; } = string.Empty;
    [AmsEmailAddress, StringLength(200)] public string? Email { get; set; }
    [AmsPhone, StringLength(30)] public string? Phone { get; set; }
    [StringLength(200)] public string? OpportunityName { get; set; }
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
    public bool? CreateNewAccount { get; set; }
    public bool? CreateNewOpportunity { get; set; }
    [StringLength(200)] public string? OpportunityName { get; set; }
    [StringLength(200)] public string? BusinessName { get; set; }
    [StringLength(50)] public string? AccountNumber { get; set; }
    [StringLength(50)] public string? TransactionTypeCode { get; set; }
    public DateTime? EffectiveDate { get; set; }
    [StringLength(2, MinimumLength = 2)] public string? State { get; set; }
    [AmsEmailAddress, StringLength(200)] public string? Email { get; set; }
    [AmsPhone, StringLength(30)] public string? Phone { get; set; }
    [Range(0, 999999999999)] public decimal? EstimatedPremium { get; set; }
    [StringLength(50)] public string? PolicyNumber { get; set; }
    [StringLength(200)] public string? ProducerName { get; set; }
    [StringLength(200)] public string? CsrName { get; set; }
    public List<ChatIntakeFollowUpTask> FollowUpTasks { get; set; } = [];
    public List<Guid> DocumentIds { get; set; } = [];
    public List<string> LinesOfBusiness { get; set; } = [];
    public List<ChatIntakeCoverageRequirement> CoverageRequirements { get; set; } = [];
    [StringLength(1000)] public string? Notes { get; set; }
    public ChatIntakeContact? NewContact { get; set; }
    [StringLength(50)] public string? PriorityCode { get; set; }
    [StringLength(2000)] public string? Description { get; set; }
    public DateTime? ExpirationDate { get; set; }
    public bool? IsRush { get; set; }
    public List<ChatIntakeRelationshipRequest> RelationshipRequests { get; set; } = [];
    public List<string> UnresolvedInstructions { get; set; } = [];
    public List<ChatIntakeProvenance> Provenance { get; set; } = [];
}
public sealed record ChatIntakeProvenance(string Field, string SourceQuote, string? SourceDate, string? Speaker);
public sealed class ChatIntakeCoverageRequirement : Ams.Application.Features.SubmissionIntake.SubmissionCoverageValues
{
    [Required, StringLength(100)] public string LineOfBusiness { get; set; } = string.Empty;
}
public sealed record ChatIntakeSchemaField(string TableName, string ColumnName, string DataType, int MaxLength, bool IsNullable);
public sealed class ChatIntakeRelationshipRequest
{
    [Required, StringLength(200)] public string TableName { get; set; } = string.Empty;
    [Required, StringLength(50)] public string Action { get; set; } = string.Empty;
    [Required, StringLength(2000)] public string Instruction { get; set; } = string.Empty;
    [Required, StringLength(2000)] public string SourceQuote { get; set; } = string.Empty;
    public Dictionary<string, string?> Values { get; set; } = [];
}
public sealed record ChatIntakeKnowledgeAdvice(string Field, Guid ConceptId, string ConceptCode, string PreferredLabel, int Version, decimal Confidence);
public sealed class ChatIntakeFollowUpTask
{
    [Required, StringLength(200)] public string Title { get; set; } = string.Empty;
    [StringLength(2000)] public string? Description { get; set; }
    [Required, StringLength(50)] public string PriorityCode { get; set; } = string.Empty;
    public Guid? AssignedToUserId { get; set; }
    public DateOnly? DueDate { get; set; }
    [Required, StringLength(2000)] public string SourceQuote { get; set; } = string.Empty;
}
public sealed class ChatIntakeContact
{
    [Required, StringLength(100)] public string? FirstName { get; set; }
    [Required, StringLength(100)] public string? LastName { get; set; }
    [Ams.Application.Common.Validation.AmsEmailAddress, StringLength(254)] public string? Email { get; set; }
    [Ams.Application.Common.Validation.AmsPhone, StringLength(50)] public string? Phone { get; set; }
    [StringLength(200)] public string? JobTitle { get; set; }
}
public sealed record ChatIntakeCandidate(Guid Id, string Label, string Detail);
public sealed record ChatIntakeOption(string OptionGroup, string OptionCode, string DisplayName);
public sealed record ChatIntakeMessage(Guid ChatIntakeMessageId, int DraftVersion, string RoleCode, string Content, DateTime CreatedDateUtc);
public sealed class ChatIntakeResolution
{
    public List<Ams.Application.Features.SubmissionIntake.IntakeCoverageDefinition> CoverageCatalog { get; set; } = [];
    public Guid? AccountId { get; set; }
    public Guid? OpportunityId { get; set; }
    public Guid? PolicyId { get; set; }
    public bool CreateNewAccount { get; set; }
    public bool CreateNewOpportunity { get; set; }
    public bool SeparateSubmission { get; set; }
    public List<Guid> LobIds { get; set; } = [];
    public List<string> CanonicalLobNames { get; set; } = [];
    public string? VerifiedPolicyNumber { get; set; }
    public string? ContactTypeCode { get; set; }
    public string? ContactTypeName { get; set; }
    public string? ContactStatusCode { get; set; }
    public int? ContactStatusCodeId { get; set; }
    public Guid? CreatedContactId { get; set; }
    public Guid? ProducerUserId { get; set; }
    public Guid? CsrUserId { get; set; }
    public List<ChatIntakeCandidate> Producers { get; set; } = [];
    public List<ChatIntakeCandidate> Csrs { get; set; } = [];
    public List<Guid> CreatedTaskIds { get; set; } = [];
    public List<ChatIntakeCandidate> Documents { get; set; } = [];
    public List<ChatIntakeKnowledgeAdvice> KnowledgeAdvice { get; set; } = [];
    public string? KnowledgeWarning { get; set; }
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
