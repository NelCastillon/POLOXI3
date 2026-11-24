using System.ComponentModel.DataAnnotations;

namespace Legal.Application.Features.Intelligence;

// Contracts for the isolated "Intelligent Search Wide" dynamic progressive disambiguation pipeline.
// Pipeline: Ambiguous Intent -> Dynamic LLM Hierarchy -> Progressive Disambiguation -> Enterprise Grounding
//           -> Candidate Elimination -> Confidence -> Verified Answer / Governed Action.

public sealed record WideSearchRequest(Guid TenantId,Guid UserId,[Required,StringLength(4000,MinimumLength=2)]string Query,[Range(1,100)]int MaximumResults=25,[Required,StringLength(120)]string CorrelationId="")
{
    public IReadOnlyCollection<string> GrantedPermissions{get;init;}=[];
    // Optional Decision Contract context. When all three are present, an accepted WIDE run is persisted
    // as an authoritative Legal_HierarchyExecution; when absent, the run is standalone/diagnostic only.
    public Guid? DecisionMatterId{get;init;}
    public Guid? DecisionContractId{get;init;}
    public int? DecisionContractVersion{get;init;}
    // 'POLOXI Engine' filter: true runs the full dynamic disambiguation + enterprise grounding pipeline;
    // false returns a pure LLM answer without hierarchy, grounding, or elimination.
    public bool UsePoloxiEngine{get;init;}=true;
    // V2.8 Clarification continuation: when the previous execution ended USER_CLARIFICATION_REQUIRED,
    // the follow-up request carries the user's clarification answer plus the target it answers.
    // The pipeline treats the answer as an added hard constraint and reweights — it never restarts blind.
    [StringLength(500)]public string? ClarificationAnswer{get;init;}
    [StringLength(300)]public string? ClarificationTarget{get;init;}
    // V2.8.5 Clarification Calibration: the continuation carries which ask/answer round this is
    // (0 = original question) and the intent entropy measured BEFORE the user's answer, so the
    // service can compute ClarificationGain = prior − current and enforce the round cap and gain
    // floor deterministically without server-side session state.
    [Range(0,10)]public int ClarificationRound{get;init;}
    [Range(0,1)]public decimal? PriorIntentEntropy{get;init;}
    // V3.2.3 AnswerKind carry-forward: the clarification answer is a parameter fill for the ORIGINAL
    // task, not a new question — the continuation inherits the original run's AnswerKind instead of
    // re-classifying the answer-polluted text (which reads like SINGLE_ANSWER/CONTENT_ENUMERATION).
    [StringLength(30)]public string? OriginalAnswerKind{get;init;}
    // V3.4 server-side continuation state: when set, the epistemic chain (original query, round,
    // prior intent entropy, answer kind, clarification target) is derived from the persisted parent
    // execution row - the client-carried fields above become legacy fallbacks only. This is the
    // continuation token for API productization: tamper-proof, tenant-scoped, replayable.
    public Guid? ParentWideExecutionId{get;init;}
    // Model selection: null/empty = Auto (feature-policy primary/fallback routing); otherwise an
    // active CHAT AI.ModelDeployment.ModelCode the pipeline routes every LLM call through.
    [StringLength(100)]public string? ModelCode{get;init;}
    // Page-scoped override: when true, the requested ModelCode is routed through EVERY LLM call,
    // including the mechanical strict-JSON stages that tiered routing would otherwise force onto the
    // fast tier (FastModelCode). Used by /legal/personalinjury_decision2 to guarantee gpt-6-astra end
    // to end. Leaves the global tiered-routing default untouched for all other callers (default false).
    public bool ForceRequestedModelAllStages{get;init;}
    // Search context (POLOXI.Legal_SearchContext.ContextCode): null/empty/GENERAL keeps the default
    // pipeline; LEGAL routes external grounding through legal sources (CourtListener + GovInfo/eCFR).
    [StringLength(50)]public string? ContextCode{get;init;}
    // Continuous-chat thread id: all runs sharing this id form one reopenable conversation. Persisted on
    // POLOXI.Legal_WideSearchRunResult.ConversationId so a whole thread reloads chronologically. Null = standalone.
    public Guid? ConversationId{get;init;}
    // R2 Matter-first proposal input: when set (and ContextCode==LEGAL), the pipeline loads one
    // immutable Matter Context Snapshot by this id and projects its distinct legal-scope + PI-profile
    // fields into the Astra proposal prompt. The original user Query is preserved verbatim and is never
    // suppressed by the matter context; loading is fail-soft so an unavailable matter never breaks search.
    public Guid? MatterId{get;init;}
    // Fresh-run override: when true, the pipeline skips all reuse/caching so every run produces an
    // independently retrieved result. This bypasses the external-knowledge snippet cache for branch
    // grounding and seed verification, forcing live provider retrieval. Default false = existing
    // cache-first behavior. Use for deliberate re-runs where a different result each time is the goal.
    public bool BypassCache{get;init;}
    // ADDITIVE Domain Pack mode (default false = existing behavior, byte-for-byte unchanged prompts).
    // When true, the WIDE proposal stages (intent + hierarchy) prepend the stored Domain Pack overlay
    // (DECISION_DISCOVERY_DOMAIN_PACK_V1) plus the complete active SELECTED_DOMAIN_PACK configuration,
    // resolved fail-soft from the matter's DomainPackCode. Scoring/competition/grounding are unchanged.
    public bool UseDomainPack{get;init;}
    // Page-scoped Blended Score override: when set, this per-run value replaces the configured
    // MatterScopeOutThreshold (the blended deterministic+LLM relevance below which an unprotected
    // Evidence Type is auto-marked OUT_OF_SCOPE). Clamped to [0,1] server-side. Null = use the
    // tenant/platform configured default. Required/document-present/PRIORITIZE targets and USER
    // decisions are never affected by this dial.
    [Range(0,1)]public decimal? MatterScopeOutThresholdOverride{get;init;}
    // Run History provenance: when this run was explicitly re-triggered from the Matter Workbench after
    // new evidence was uploaded, these optional fields carry the triggering upload batch and the number
    // of accepted documents so the persisted AnalysisRun is labeled "Re-scored after N document(s) added"
    // and visibly ties the decision (and any outcome flip) to the documents that caused it. Absent =
    // the existing decision/clarification trigger labeling is used unchanged.
    public Guid? TriggerUploadBatchId{get;init;}
    [Range(0,1000)]public int? TriggerDocumentCount{get;init;}
}

// Database-backed model option for the wide-search Model dropdown (active CHAT deployments).
public sealed record WideModelOptionDto(string ModelCode,string DeploymentName,string? ModelFamily);

// Database-backed context option for the wide-search Context dropdown (POLOXI.Legal_SearchContext).
public sealed record WideSearchContextDto(string ContextCode,string DisplayName,string? Description,bool IsDefault);

// Database-backed example prompt chip for the wide-search composer (POLOXI.Legal_SearchExamplePrompt).
public sealed record WideSearchExamplePromptDto(string Label,string PromptText,string? ContextCode);

// Well-known search context codes (POLOXI.Legal_SearchContext.ContextCode).
public static class WideSearchContexts
{
    public const string General="GENERAL";
    public const string Legal="LEGAL";
}

// A single Legal Grounding configuration row (Core.ConfigurationSetting) surfaced on /legal/configuration.
// IsEncrypted values (CourtListener token, GovInfo key) are masked for display; SettingValue carries the
// masked placeholder on read and the new plain value on save.
public sealed record LegalGroundingSettingDto(
    string SettingKey,
    string SettingValue,
    string DataTypeCode,
    string? Description,
    bool IsEncrypted);

// Create/update request for a Legal Grounding configuration row (Platform scope, ModuleCode=Intelligence).
public sealed record SaveLegalGroundingSettingRequest(
    string SettingKey,
    string SettingValue,
    string DataTypeCode,
    string? Description,
    bool IsEncrypted);

// A single Epistemic Authority (POLOXI EA) configuration row surfaced on /legal/configuration.
// EffectiveValue is the runtime value after tenant→platform→code fallback; PlatformValue is the
// platform default; HasTenantOverride indicates a tenant-scoped row exists for the current tenant.
public sealed record EpistemicSettingDto(
    string SettingKey,
    string EffectiveValue,
    string PlatformValue,
    string DataTypeCode,
    string? Description,
    bool HasTenantOverride);

// Create/update request for an Epistemic Authority configuration row. When Scope is 'Tenant' the
// value is stored as a tenant override; 'Platform' updates the shared default.
public sealed record SaveEpistemicSettingRequest(
    string SettingKey,
    string SettingValue,
    string Scope);

// Matter evidence-scope threshold settings (Intelligence.SearchWide.MatterScope*) stored in
// Core.ConfigurationSetting. These tune the per-matter Evidence Type scope gate (blended-score
// cutoff, pending-review band, decisive-passage and mapped-passage floors). EffectiveValue is the
// runtime value after tenant->platform->code fallback; PlatformValue is the platform default;
// HasTenantOverride indicates a tenant-scoped row exists for the current tenant.
public sealed record MatterScopeSettingDto(
    string SettingKey,
    string EffectiveValue,
    string PlatformValue,
    string DataTypeCode,
    string? Description,
    bool HasTenantOverride);

// Create/update request for a matter evidence-scope threshold. When Scope is 'Tenant' the value is
// stored as a tenant override; 'Platform' updates the shared default.
public sealed record SaveMatterScopeSettingRequest(
    string SettingKey,
    string SettingValue,
    string Scope);

// V3.4: continuation state loaded server-side from POLOXI.WideExecution (tenant-scoped).
// Null when the parent id does not exist for the tenant - the service falls back to client fields.
public sealed record WideContinuationState(Guid WideExecutionId,string QueryText,int ClarificationRound,decimal? IntentEntropy,string? AnswerKindCode,string? ClarificationTarget);

public sealed record WideBranchDto(Guid WideBranchId,Guid? ParentWideBranchId,int LevelNumber,string BranchCode,string DisplayName,string Interpretation,string? CapabilityCode,string? SearchText,string GroundingStatusCode,int EvidenceCount,decimal Confidence,bool ContinueNarrowing,string? StopReason,bool IsEliminated,string? EliminationReason,int SortOrder)
{
    // V2.1 branch lifecycle state: ACTIVE, SECONDARY, DORMANT, or PRUNED (constraint violation only).
    public string BranchStateCode{get;init;}=WideBranchStates.Active;
    // V2.3 semantic type: ALTERNATIVE (mutually exclusive competing interpretation, entropy-eligible)
    // or DIMENSION (jointly valid criterion; excluded from winner-take-all entropy).
    public string SemanticTypeCode{get;init;}=WideBranchSemanticTypes.Alternative;
    public string BranchRoleCode{get;init;}=WideBranchRoles.Preference;
    // Three-score model: what the LLM initially thought, what evidence supports, and what POLOXI concludes.
    public decimal InterpretationPrior{get;init;}
    public decimal EvidenceSupport{get;init;}
    public decimal PoloxiConfidence{get;init;}
}

// V2.1 branch lifecycle states. PRUNED is reserved for hard-constraint violations, explicit
// contradictions, or structurally invalid branches; lacking enterprise evidence or a low
// interpretation prior demotes a branch to SECONDARY/DORMANT instead of eliminating it.
// V3.0 adds RESOLVED: an evidence-settled branch removed from further INVESTIGATION attention
// (it stays in the answer path with its final scores). Reversible: a material evidence-support
// change reopens it — "reversible uncertainty, irreversible invalidation".
public static class WideBranchStates
{
    public const string Active="ACTIVE";
    public const string Secondary="SECONDARY";
    public const string Dormant="DORMANT";
    public const string Pruned="PRUNED";
    public const string Resolved="RESOLVED";
}

// ── V3.0 Evidence-Guided Adaptive Narrowing ────────────────────────────────────
// POLOXI's default behavior is NARROW: each useful iteration should shrink the reasoning space
// (branches), the candidate space, and unresolved uncertainty. Expansion is permitted ONLY when
// newly grounded evidence demonstrates the current space may be incomplete (discovery admission
// gate + per-round budget), after which narrowing resumes. All decisions are deterministic — the
// LLM proposes; evidence validates; the POLOXI Narrowing Policy decides.

// Per-round directional trend of the reasoning/candidate spaces.
public static class WideNarrowingTrends
{
    public const string Narrowing="NARROWING";   // spaces shrank or uncertainty fell
    public const string Stable="STABLE";         // no material change
    public const string Expansion="EXPANSION";   // evidence-justified admissions grew a space
    public const string Reopened="REOPENED";     // a resolved branch was reopened by changed evidence
    public const string Converged="CONVERGED";   // uncertainty below trigger — no further rounds needed
}

// V3.0 candidate narrowing states. ELIMINATED is soft (evidence currently uncompetitive — can
// return); INVALIDATED is hard (constraint violation — terminal). A candidate is NEVER deferred
// or eliminated solely because evidence is missing: missing evidence ⇒ WATCH ⇒ investigate.
public static class WideCandidateStates
{
    public const string Active="ACTIVE";
    public const string Watch="WATCH";
    public const string Deferred="DEFERRED";
    public const string Eliminated="ELIMINATED";
    public const string Invalidated="INVALIDATED";
    public const string Admitted="ADMITTED";
    public const string NewlyDiscovered="NEWLY_DISCOVERED";
    public const string DiscoveredNotAdmitted="DISCOVERED_NOT_ADMITTED";
}

// One provenance-preserving narrowing state transition (branch or candidate) with its reason.
public sealed record WideNarrowingTransitionDto(string SubjectTypeCode,string SubjectName,string PreviousStateCode,string NewStateCode,string Reason);

// One narrowing evaluation: before/after space sizes, uncertainty, measured gain, trend, and the
// individual audited transitions. Rendered by the UI and persisted for audit (never deleted).
public sealed record WideNarrowingIterationDto(int RoundNumber,string TrendCode,int ActiveBranchCountBefore,int ActiveBranchCountAfter,int CandidateCountBefore,int CandidateCountAfter,decimal NormalizedEntropyBefore,decimal? NormalizedEntropyAfter,decimal? ActualInformationGain,IReadOnlyCollection<WideNarrowingTransitionDto> Transitions)
{
    // Candidates admitted this round through the discovery gate (joined the NEXT round's entropy basis).
    public int AdmittedCandidateCount{get;init;}
    // Names discovered but NOT admitted (insufficient discovery evidence or budget) — disclosed, never hidden.
    public int DiscoveredNotAdmittedCount{get;init;}
    // Branches marked RESOLVED (settled) and branches reopened by changed evidence this round.
    public int ResolvedBranchCount{get;init;}
    public int ReopenedBranchCount{get;init;}
}

// V2.3 semantic branch types. ALTERNATIVE branches compete (only one primary interpretation is
// expected to win) and are the correct domain for Shannon entropy. DIMENSION branches are
// complementary criteria that can all be simultaneously true; they feed the Candidate x Dimension
// matrix and are scored on importance/evidence coverage, never winner-take-all entropy.
public static class WideBranchSemanticTypes
{
    public const string Alternative="ALTERNATIVE";
    public const string Dimension="DIMENSION";
}

// V3.12 explicit branch semantic ROLE, assigned by the hierarchy LLM at proposal time (the same
// LLM-proposes/POLOXI-enforces pattern as SemanticTypeCode). Deterministic scoring math acts on
// the role; keyword heuristics remain only as a fallback when the role is absent/unknown.
//   HARD_CONSTRAINT → failure can invalidate a candidate (never scored as a preference)
//   GUARDRAIL       → weak performance penalizes the composite (veto-style, non-compensatory)
//   PREFERENCE      → higher score improves the candidate (ordinary compensatory criterion)
//   CONTEXT         → does not directly score candidates (process/reasoning/meta branches)
public static class WideBranchRoles
{
    public const string HardConstraint="HARD_CONSTRAINT";
    public const string Guardrail="GUARDRAIL";
    public const string Preference="PREFERENCE";
    public const string Context="CONTEXT";
}

// V2.3 entropy basis: which belief distribution uncertainty was measured over.
// BRANCH = competing ALTERNATIVE interpretation branches; CANDIDATE = the deterministic
// candidate-signal distribution (used when the hierarchy is dimension-dominated, so Information
// Gain targets "which candidate wins" instead of "which dimension wins").
public static class WideEntropyBases
{
    public const string Branch="BRANCH";
    public const string Candidate="CANDIDATE";
}

// Async start+poll transport for long-running wide searches: the API starts the pipeline on a
// background task and the client polls for completion, so no HTTP request outlives the pipeline.
// Transport-only — POLOXI itself runs unchanged.
public sealed record WideSearchOperationStartResponse(Guid OperationId);

public sealed record WideSearchOperationStatusResponse(Guid OperationId,string StatusCode,WideSearchResponse? Response,string? ErrorMessage);

// ── /legal/search Run History (per-user) ────────────────────────────────────────────────────────
// Lightweight list projection for the inline Run History panel. One row per captured standalone Wide
// run, newest first, scoped to the running user. Promoted scalar metrics drive the premium cards;
// the full reopenable response lives in the detail payload (fetched on demand).
public sealed record WideSearchRunSummaryDto(
	Guid WideSearchRunResultId,
	Guid WideExecutionId,
	string Query,
	string? StatusCode,
	string? TerminationReasonCode,
	string? AnswerKindCode,
	string? FinalAnswer,
	decimal FinalConfidence,
	decimal? DecisionConfidence,
	int DepthReached,
	int LlmCallCount,
	int BranchCount,
	int CandidateCount,
	int ExternalEvidenceCount,
	int EnterpriseEvidenceCount,
	decimal EvidenceCoverage,
	string? ProviderCodeUsed,
	string? ModelCodeUsed,
	string? ContextCode,
	long DurationMilliseconds,
	DateTime CreatedDateUtc,
	Guid? ConversationId=null,
	// Enterprise Search Quality Indicator persisted at run time (0475). Null for runs captured before the
	// quality feature or when scoring failed soft.
	decimal? QualityScore=null,
	string? QualityGrade=null);

// Paged history result for the inline panel (newest first).
public sealed record WideSearchRunHistoryPage(IReadOnlyCollection<WideSearchRunSummaryDto> Items,int Page,int PageSize,int TotalCount)
{
	public int TotalPages=>PageSize<=0?0:(int)Math.Ceiling(TotalCount/(double)PageSize);
}

// Full reopen payload: the saved WideSearchResponse rehydrated verbatim plus its header metadata so
// the page can render the exact saved result read-only.
public sealed record WideSearchRunDetailDto(
	Guid WideSearchRunResultId,
	Guid WideExecutionId,
	string Query,
	string? ContextCode,
	DateTime CreatedDateUtc,
	WideSearchResponse? Response,
	Guid? ConversationId=null);

// Capture envelope written once per standalone /legal/search run. DetailJson is the loss-free
// serialized WideSearchResponse; promoted fields are derived from the response for the list projection.
public sealed record WideSearchRunCapture(
	Guid TenantId,
	Guid UserId,
	string? ContextCode,
	WideSearchResponse Response,
	string DetailJson,
	Guid? ConversationId=null);

// One run within a reopened conversation thread (ordered oldest-first). DetailJson rehydrates the
// full WideSearchResponse; Query is the user text for that turn.
public sealed record WideConversationTurnDto(Guid WideSearchRunResultId,Guid WideExecutionId,string Query,string? ContextCode,DateTime CreatedDateUtc,WideSearchResponse? Response);

// ── Enterprise Search Quality Indicator ──────────────────────────────────────────────────────────────
// Per-result quality assessment attached to WideSearchResponse and persisted with each run. Composed by a
// deterministic, DB-backed scorer (0475 rubric) with an optional fail-soft LLM suggestion refinement.
public sealed record SearchQualityAssessmentDto(
	decimal Score,                 // composite 0..1
	int Percent,                   // Score rounded to 0..100 for display
	string Grade,                  // A..E
	string GradeLabel,             // e.g. "Excellent"
	string GradeColorHex,          // band color for the badge
	IReadOnlyCollection<SearchQualityFactorScoreDto> Factors,
	IReadOnlyCollection<SearchQualitySuggestionDto> Suggestions);

// One scored factor in the breakdown (already normalized and weighted).
public sealed record SearchQualityFactorScoreDto(
	string FactorCode,
	string DisplayName,
	string? Description,
	decimal RawValue,              // the underlying signal value
	decimal NormalizedValue,       // 0..1 after min/max normalization
	decimal Weight,                // configured weight
	decimal WeightedScore);        // NormalizedValue * Weight contribution

// An actionable suggestion surfaced to the user (e.g. a better model for this search type).
public sealed record SearchQualitySuggestionDto(
	string Kind,                   // MODEL / CONTEXT / QUERY / GENERAL
	string Message,
	string? RecommendedModelCode=null,
	string? RecommendedModelLabel=null);

// ── Search Quality configuration projections (DB-backed, read by the scorer) ──
public sealed record SearchQualityFactorConfigDto(
	string FactorCode,
	string DisplayName,
	string? Description,
	string MetricCode,
	decimal Weight,
	decimal MinValue,
	decimal MaxValue,
	bool HigherIsBetter,
	int SortOrder);

public sealed record SearchQualityGradeBandDto(
	string Grade,
	string Label,
	decimal MinScore,
	string ColorHex,
	int SortOrder);

public sealed record SearchModelRecommendationDto(
	string? AnswerKindCode,
	string? ContextCode,
	string RecommendedModelCode,
	string RecommendedModelLabel,
	string Rationale,
	int Priority);

public sealed record SearchQualityConfig(
	IReadOnlyCollection<SearchQualityFactorConfigDto> Factors,
	IReadOnlyCollection<SearchQualityGradeBandDto> GradeBands,
	IReadOnlyCollection<SearchModelRecommendationDto> ModelRecommendations);

// V3.12 P0 stage telemetry: per-LLM-stage wall time and token counts, collected in-memory during
// the run and disclosed on the response so latency regressions are visible without querying
// AI.Execution by hand. Diagnostic only — never feeds any scoring or routing decision.
public sealed record WideStageTimingDto(string StageCode,long DurationMilliseconds,int InputTokenCount,int OutputTokenCount,string? ModelCode);

// R2 DEV diagnostic surface for the immutable Matter Context Snapshot projected into the proposal
// prompts. Diagnostic only — never evidence. SerializedContext is the exact block appended to the
// intent/hierarchy prompts so DEV can verify field identity/provenance end-to-end.
public sealed record WideMatterContextDiagnosticDto(Guid MatterId,string? DomainPackCode,string? PracticeAreaCode,string SerializedContext,bool ProjectedIntoPrompt)
{
    // R3 decision ownership + Domain Pack verification. ResolvedDomainPackId proves a specific DB-backed
    // pack was resolved (not inferred from PracticeArea); DecisionIntent + reason record whether the run
    // evaluates competing dispositions or drafts an already-specified one.
    public Guid? ResolvedDomainPackId { get; init; }
    public string? ResolvedDomainPackCode { get; init; }
    public string? DecisionIntent { get; init; }
    public string? DecisionIntentReason { get; init; }
    public bool CurrentOutcomeIsHardConstraint { get; init; }
    // R3 competition accountability: on an EVALUATE run this records whether genuine candidate competition
    // ran and, if not, a typed reason (e.g. NOT_APPLICABLE, RAN, NO_COMPETING_CANDIDATES,
    // BUDGET_EXHAUSTED). Never null on a legal EVALUATE run so a silent skip is impossible to hide.
    public string? CandidateCompetitionStatus { get; init; }

    // R4 Outcome-Dependency Normalization Gate observability. All null/false on a run that did not reach
    // the shared gate (non-legal, flag off, or fail-soft skip), so absence is explicit, never hidden.
    // SemanticProposalStatus / NormalizationGateStatus record whether the gate ran and its terminal state;
    // the counts expose the exact normalization + registration outcome; RegisteredCandidateIds are the
    // eligible representative ids handed to the candidate competition; DecisionReadinessStatus records
    // whether authoritative scoring proceeded or was blocked by the unchanged evidence/readiness rules.
    public string? SemanticProposalStatus { get; init; }
    public int OutcomeNodeCount { get; init; }
    public int ProposedCandidateCount { get; init; }
    public string? NormalizationGateStatus { get; init; }
    public int NormalizedCandidateCount { get; init; }
    public int MergeCount { get; init; }
    public int KeepDistinctCount { get; init; }
    public int RequiresReviewCount { get; init; }
    public int SharedDependencyCount { get; init; }
    public int CandidateDependencyRelationCount { get; init; }
    public string? RegistrationPlanStatus { get; init; }
    public string? CoreRegistrationStatus { get; init; }
    public IReadOnlyCollection<string> RegisteredCandidateIds { get; init; } = [];
    public string? CompetitionEligibility { get; init; }
    public IReadOnlyCollection<string> ScoredCandidateIds { get; init; } = [];
    public string? DecisionReadinessStatus { get; init; }
}

// R5 Legal Decision Processing Inspector — a structured, actual-data projection of the full processing
// sequence executed by the dynamic PI pipeline. Diagnostic only; every field carries the value the run
// actually produced (or an explicit MISSING / NOT_REACHED marker), never an inferred or placeholder
// value, and it is assembled from captured run state without any additional LLM call. Null on a run that
// was not a matter-backed legal EVALUATE run (the inspector is legal-decision specific).
public sealed record WideDecisionInspectorDto(
    WideInspectorExecutionModeDto ExecutionMode,
    IReadOnlyCollection<WideInspectorStageDto> Stages,
    IReadOnlyCollection<WideInspectorCandidateDto> NormalizedCandidates,
    IReadOnlyCollection<WideInspectorDependencyDto> SharedDependencies,
    IReadOnlyCollection<WideInspectorRejectedDto> RejectedObjects)
{
    // Universal Legal Factor Inventory — the domain-agnostic view of the factors required to evaluate
    // every proposed outcome, their sources/values/availability/verification, and their Candidate×Factor
    // relationships. Projected from the SAME normalization plan + matter context; null when the inventory
    // could not be built (no validated plan). Diagnostic only; no additional model call.
    public WideFactorInventoryDto? FactorInventory { get; init; }
}

// Execution isolation + feature mode (§7). Records exactly which route/kind/mode executed so pipeline
// execution is never inferred from AnswerKind. GateMode is DISABLED / SHADOW / ENABLED. Prompt identity
// is MISSING (null) when the run did not capture it — never fabricated.
public sealed record WideInspectorExecutionModeDto(
    string ExecutionRoute,
    string? AnswerKind,
    bool IsLegalDecisionEvaluationRun,
    string GateMode,
    string? NormalizationMode,
    string? PromptKey,
    string? PromptVersion,
    string? PromptHash);

// One processing stage (§1). Status is one of COMPLETED / INCOMPLETE / FAILED / BLOCKED / MISSING /
// NOT_REACHED. Required/Available/Missing factors, validation errors, processing performed, actual
// output, duration, and blocking reason are all captured from the real run; absence is explicit.
public sealed record WideInspectorStageDto(
    string StageCode,
    string StageName,
    string Status,
    string? InputSource,
    string? ActualInput,
    IReadOnlyCollection<string> RequiredFactors,
    IReadOnlyCollection<string> AvailableFactors,
    IReadOnlyCollection<string> MissingFactors,
    IReadOnlyCollection<string> ValidationErrors,
    string? ProcessingPerformed,
    string? ActualOutput,
    long? DurationMilliseconds,
    string? BlockingReason);

// One normalized candidate row (§4). IdentityDecision is MERGE / KEEP_DISTINCT / REQUIRES_REVIEW.
public sealed record WideInspectorCandidateDto(
    string NormalizedCandidateId,
    string OriginalTitle,
    string SemanticRole,
    string IdentityDecision,
    string MaterialDistinction,
    IReadOnlyCollection<string> OriginMappings,
    IReadOnlyCollection<string> OriginatingOutcomeNodeIds,
    bool CompetitionEligible,
    bool ReachedScoring,
    string DecisionReason);

// One shared dependency row (§5). Shown once with links to all related candidates — never duplicated.
public sealed record WideInspectorDependencyDto(
    string DependencyId,
    string DependencyType,
    string Proposition,
    IReadOnlyCollection<string> RelatedCandidateIds,
    string RelationType,
    string VerificationState,
    string? UnresolvedInformation);

// A proposed object the gate rejected during normalization (§4/§6 provenance). Never silently dropped.
public sealed record WideInspectorRejectedDto(string ObjectKind,string Identifier,string Reason);

// ── Universal Legal Factor Inventory ────────────────────────────────────────────────────────────
// A single, domain-agnostic inventory of the factors required to evaluate EVERY proposed outcome.
// Shared factors carry ONE global identity (Factors) and connect to candidates through separate
// Candidate×Factor relationships (Relationships) — a shared factor is never duplicated per candidate.
// Populated from the SAME registration plan + immutable matter context + resolved Domain Pack the run
// already produced. No additional LLM call. Missing values remain explicit (Availability=MISSING).
public sealed record WideFactorInventoryDto(
    IReadOnlyCollection<WideFactorDto> Factors,
    IReadOnlyCollection<WideCandidateFactorRelationDto> Relationships,
    WideFactorInventorySourceStatusDto SourceStatus,
    int CandidateCount,
    int SharedFactorCount,
    int MissingFactorCount)
{
    // ── Validated Candidate Competition readiness summary (additive, non-breaking) ──
    // True when the competition result must be presented as PROVISIONAL (unresolved decision contract or
    // unresolved material dependency) rather than a validated/verified recommendation.
    public bool IsProvisional { get; init; } = true;
    // Human-facing readiness status (e.g. READY / BLOCKED / PROVISIONAL) surfaced alongside the ranking.
    public string DecisionReadinessStatus { get; init; } = "PROVISIONAL";
    // Count of source-value bindings the validator rejected as category mismatches (never established).
    public int RejectedBindingCount { get; init; }
    // Explicit, ordered blocking obligations that keep the decision from being safe to act on.
    public IReadOnlyCollection<string> BlockingObligations { get; init; } = [];
    // Count of factors whose proposition has conflicting values across more than one matter source/document.
    // A non-zero count means at least one proposition is CONTRADICTED and the result must stay provisional.
    public int ContradictedFactorCount { get; init; }
    // Milestone B: count of REQUIRED candidate→factor relationships whose dependency basis is not validated
    // (a REQUIRED link with no substantive legal/logical rationale). These must never present as established.
    public int UnvalidatedRequiredCount { get; init; }
    // Milestone B: count of REQUIRED dependencies that are validated but not yet established (missing,
    // rejected, contradicted, or merely supplied). Protects against "2-of-3 required" over-crediting.
    public int UnsatisfiedRequiredDependencyCount { get; init; }
}

// One global factor. Exposes the required eight-field contract plus the engineering identities needed
// for correct registration. FactorId is the stable global identity; a single factor may relate to many
// candidates through WideCandidateFactorRelationDto. ActualValue/Availability/VerificationStatus reflect
// ACTUAL captured state — MISSING/UNVERIFIED when the matter/documents/evidence do not supply a value.
public sealed record WideFactorDto(
    // ── Eight-field universal contract ──
    string FactorName,
    string Source,               // MATTER_DATA / UPLOADED_DOCUMENT / LLM_SEMANTIC / DOMAIN_PACK / (composite)
    string? ActualValue,         // null when no case-specific value is available (explicit MISSING)
    string Availability,         // AVAILABLE / MISSING / INCOMPLETE / INVALID
    string VerificationStatus,   // SUPPLIED / VERIFIED / UNVERIFIED / BLOCKED
    string Requirement,          // what must be established/considered
    IReadOnlyCollection<string> Relationships, // relation types across all candidates (REQUIRED, SUPPORTS, …)
    string? MissingInformation,  // what is still required; null when nothing outstanding
    // ── Engineering identities ──
    string FactorId,
    string FactorType,           // LEGAL / FACTUAL / PROCEDURAL / EVIDENTIARY / ECONOMIC
    string ValueSource,          // where the actual value came from (or MISSING)
    string? SourceLocation,      // document/matter-field reference, when known
    string ValidationStatus,     // VALID / INCOMPLETE / INVALID
    string NodeKind = "ATOMIC")  // ATOMIC (leaf L3 factor) / PARENT (broad L1/L2 grouping)
{
    // ── Validated Candidate Competition (additive, non-breaking) ──
    // Graded evidence-admission state for this factor's support, drawn from the DB-backed ladder
    // (SUPPLIED / SOURCE_AVAILABLE / EXTRACTED / SUPPORTED / VERIFIED / CONTRADICTED / UNRESOLVED).
    public string EvidenceAdmissionState { get; init; } = "SUPPLIED";
    // Whether this factor's current admission state may influence the evidence-backed score component.
    public bool CountsTowardEvidenceScore { get; init; }
    // Outcome of proposition-specific fact binding: ADMITTED (source value matches the proposition),
    // REJECTED (category mismatch — value preserved but not established), REQUIRES_VERIFICATION (ambiguous),
    // or NONE (no value supplied).
    public string BindingAdmissibility { get; init; } = "NONE";
    // The precise, actionable verification obligation generated when a value is not established; null when none.
    public string? VerificationObligation { get; init; }
    // Conflicting values captured for THIS proposition from more than one matter source/document. Empty when
    // no conflict exists. Each entry is a human-readable "source:value" conflict descriptor. A non-empty set
    // means the proposition is CONTRADICTED and must not be treated as established regardless of any single
    // supplied value.
    public IReadOnlyCollection<string> Contradictions { get; init; } = [];

    // Actual, linkable references that back (or relate to) this factor: matter/profile fields, uploaded
    // documents, admitted evidence, proposed/key legal authorities, and decision-channel contributions.
    // Each chip carries the real entity navigation route when known so the attorney can open the source.
    // Empty when nothing in the run references this factor. References are additive transparency: they only
    // RAISE status through the existing admission gate, never lower or fabricate it.
    public IReadOnlyCollection<WideFactorReferenceDto> References { get; init; } = [];

    // Provenance of the matched matter/profile field that supplied ActualValue (UNKNOWN / SUPPLIED /
    // VERIFIED / DISPUTED / INFERRED). Surfaces the profile's own verification status directly on the factor
    // so a VERIFIED profile field is no longer silently downgraded to UNVERIFIED. Null when no field matched.
    public string? MatterProvenance { get; init; }
}

// One actual, linkable reference backing or relating to a factor. KindCode identifies the source channel
// (MATTER_FIELD / PROFILE_FIELD / DOCUMENT / EVIDENCE / LEGAL_AUTHORITY / CHANNEL). Label is the chip text,
// Reference is the human citation/source location, NavigationRoute (when present) links to the real entity,
// and VerificationState reflects the source's own status (VERIFIED / UNVERIFIED / SUPPLIED / ADMITTED / …).
public sealed record WideFactorReferenceDto(
    string KindCode,
    string Label,
    string? Reference,
    string? NavigationRoute,
    string VerificationState)
{
    // Optional document deep-link context so a reusable reference popup can open the ACTUAL source document
    // and surface the exact passage line that backs the proposition. All additive and nullable: when a
    // reference has no underlying document/passage (e.g. a matter field or an authority), these stay null and
    // the popup degrades gracefully to citation-only. Never fabricated.
    public Guid? DocumentId { get; init; }
    public Guid? DocumentVersionId { get; init; }
    public Guid? PassageId { get; init; }
    public int? PageNumber { get; init; }
    public string? LineReference { get; init; }
    // The exact text excerpt from the source that links to the proposition (the "actual line inside the
    // document"). Empty when no passage text is available.
    public string? Excerpt { get; init; }
}

// One Candidate×Factor relationship. The same shared factor may have different relationships with
// different candidates (e.g. REQUIRED for one, SUPPORTS another). Reuses the existing relation
// vocabulary: REQUIRED, SUPPORTS, DEFEATS, CONDITIONAL, ALTERNATIVE, NOT_APPLICABLE.
public sealed record WideCandidateFactorRelationDto(
    string CandidateId,
    string CandidateTitle,
    string FactorId,
    string FactorName,
    string RelationType,
    bool IsRequired,             // required-to-establish vs merely evaluative
    string? Rationale)
{
    // Whether this relationship passed semantic dependency validation (vs mere lexical overlap). When
    // false the relation is retained for transparency but must not be treated as an established REQUIRED link.
    public bool IsValidatedRelation { get; init; } = true;
}

// Source availability + retrieval status for the four information sources (§4). Each flag reflects the
// ACTUAL run: whether matter data was loaded, a domain pack was verifiably resolved, and whether the
// document corpus / validated evidence were reachable — never a fabricated success state.
public sealed record WideFactorInventorySourceStatusDto(
    bool MatterDataLoaded,
    int MatterFieldCount,
    bool DomainPackResolved,
    string? DomainPackCode,
    string DocumentCorpusStatus, // AVAILABLE / NOT_REACHED / NONE
    string EvidenceStatus);      // ADMITTED / NONE / NOT_REACHED



public sealed record WideSearchResponse(Guid WideExecutionId,string Query,string StatusCode,string TerminationReasonCode,int DepthReached,int LlmCallCount,decimal FinalConfidence,string AnswerVerificationCode,string? FinalAnswer,IReadOnlyCollection<WideBranchDto> Branches,IReadOnlyCollection<PoloxiEvidenceDto> Evidence,IReadOnlyCollection<WideActionSuggestionDto> SuggestedActions,long DurationMilliseconds)
{
    // V3.12 P0: per-stage LLM latency/token disclosure (diagnostic only).
    public IReadOnlyCollection<WideStageTimingDto> StageTimings{get;init;}=[];
    // Real-world references produced by the LLM from the top interpretive narrowing paths.
    // Displayed in Authorized Evidence with links to the actual external sites; never enterprise-verified.
    public IReadOnlyCollection<WideExternalReferenceDto> ExternalReferences{get;init;}=[];
    // Actual LLM-answered result sets for the top interpretive narrowing paths (branch sub-header text fed
    // back to the LLM). Displayed in Authorized Evidence as complete result sets, ordered by branch scoring;
    // never enterprise-verified.
    public IReadOnlyCollection<WideInterpretiveResultDto> InterpretiveResults{get;init;}=[];
    // Fresh external snippets that grounded the answer (Stage 2.5); empty when live grounding is disabled.
    public IReadOnlyCollection<WideExternalKnowledgeSnippet> ExternalKnowledge{get;init;}=[];
    // V3.20: AI-proposed legal authorities used only as retrieval leads (never evidence). Surfaced in a
    // distinctly-labeled, non-evidence UI panel with per-item VERIFIED/UNVERIFIED status. Empty when the
    // EnableLegalAuthorityProposal flag is off or the question is non-legal.
    public IReadOnlyCollection<WideProposedAuthorityDto> ProposedLegalAuthorities{get;init;}=[];
    // V2.1: query contract extracted before hierarchy generation (constraints vs ambiguities vs output shape).
    public WideQueryContract? QueryContract{get;init;}
    // R2 DEV diagnostic: the serialized immutable Matter Context Snapshot projected into the proposal
    // prompts (distinct legal fields + provenance), plus the applied Domain Pack code. Null when no matter
    // was selected or the load failed. Diagnostic only — never evidence, never gates anything.
    public WideMatterContextDiagnosticDto? MatterContext{get;init;}
    public Decision.MatterIntegrityAssessment? MatterIntegrity{get;init;}
    public Decision.DomainPackConceptCoverage? DomainPackConceptCoverage{get;init;}
    public IReadOnlyList<Decision.DomainPackDimensionManifest>? DomainPackL3Coverage{get;init;}
    public IReadOnlyList<Decision.CompetingOutcomeComparison>? CompetingOutcomeComparisons{get;init;}
    public bool? PropositionProvenancePersistenceFailed{get;init;}
    // R5 Legal Decision Processing Inspector: the structured, actual-data projection of the full
    // processing sequence (contract → outcomes → proposal → dependencies → validation → normalization →
    // registration → evaluation/readiness). Null on a non-legal / non-EVALUATE run. Diagnostic only.
    public WideDecisionInspectorDto? DecisionInspector{get;init;}
    // V3.2: the governing AnswerKind classification (ENTITY_RANKING / CONTENT_ENUMERATION / SINGLE_ANSWER)
    // and whether kind-aware budget routing actually tuned this execution's workflow.
    public string? AnswerKindCode{get;init;}
    // The classified follow-up intent (NARROW/RERANK/ENRICH/EXPLAIN/PIVOT/RESET) when this response was
    // produced by the conversation-turn follow-up path; null for a root execution. Lets the UI label the
    // turn and render a 'new context' divider for RESET.
    public string? FollowUpIntentCode{get;init;}
    public bool AnswerKindRoutingApplied{get;init;}
    // Actual provider/model that composed the final answer (resolved by the router: explicit override or Auto route).
    public string? ProviderCodeUsed{get;init;}
    public string? ModelCodeUsed{get;init;}
    // Raw first LLM result: the ranked list the selected model returns for the PLAIN query in a single
    // shot — exactly as if the user prompted the model's own chat interface. Captured in parallel with
    // the POLOXI pipeline for comparison only; never evidence-weighted, filtered, or competed.
    public IReadOnlyCollection<WideInterpretiveResultItemDto> LlmRawItems{get;init;}=[];
    // V2.1: cross-branch candidate competition results (composite ranking honoring hard constraints).
    public IReadOnlyCollection<WideCandidateDto> Candidates{get;init;}=[];
    // V3.15 Grouped ambiguity execution: L1 interpretation groups with their own branch/result/evidence
    // projection. This preserves the full POLOXI run while preventing unrelated meanings from being
    // visually merged into one result universe.
    public IReadOnlyCollection<WideAmbiguityGroupDto> AmbiguityGroups{get;init;}=[];
    // V2.1: share of surviving branches supported by at least one evidence item (external or enterprise).
    public decimal EvidenceCoverage{get;init;}
    // V2.5 Decision Evidence Coverage: share of the branches that actually drive the final
    // Candidate × Branch competition that are supported by evidence. Deep hierarchy leaves without
    // evidence should not drag down confidence in an answer whose DECIDING dimensions are grounded.
    public decimal DecisionEvidenceCoverage{get;init;}
    public int ExternalEvidenceCount{get;init;}
    public int EnterpriseEvidenceCount{get;init;}
    // Human-readable reason when external grounding yielded nothing because the provider itself failed
    // (rejected credentials, quota, transport). Null when grounding ran normally. Presentation-only:
    // evidence gates and scoring are unchanged; this only explains a 0 instead of hiding it.
    public string? GroundingWarning{get;init;}
    // V2.2: deterministic Shannon entropy over ACTIVE/SECONDARY branches (bits) measured at start and end.
    public decimal InitialEntropy{get;init;}
    public decimal FinalEntropy{get;init;}
    public decimal InitialNormalizedEntropy{get;init;}
    public decimal FinalNormalizedEntropy{get;init;}
    // V2.2: measured (never LLM-estimated) total uncertainty reduction across information rounds.
    public decimal TotalActualInformationGain{get;init;}
    // V2.3: which distribution execution-level entropy was measured over (BRANCH or CANDIDATE).
    public string EntropyBasisCode{get;init;}=WideEntropyBases.Branch;
    // V2.2: audit of every information-directed exploration round executed.
    public IReadOnlyCollection<WideInformationRoundDto> InformationRounds{get;init;}=[];
    // V2.6 Candidate Stability: deterministic convergence signals measured across information rounds.
    // WinnerStability = share of measurement points where the same candidate led the deterministic
    // signal ranking; TopKStability = average overlap of the top-K set between consecutive rounds.
    // 1.0 when fewer than two measurement points exist (neutral, never penalizing).
    public decimal? WinnerStability{get;init;}
    public decimal? TopKStability{get;init;}
    // V2.6 Decision Confidence: how confident POLOXI is in the FINAL RANKING — blends decision evidence
    // coverage, top-candidate separation, winner stability, and answer confidence. Replaces
    // hierarchy-coverage-dominated confidence as the user-facing confidence for wide searches.
    public decimal? DecisionConfidence{get;init;}
    // V2.8 Clarification Gate: when POLOXI cannot responsibly resolve the ambiguity (compound gate:
    // low decision confidence AND unstable winner AND thin candidate margin AND a high-value
    // unresolved information target), it returns USER_CLARIFICATION_REQUIRED with a deterministic
    // clarification question instead of pretending certainty. Options are rendered from the top
    // competing candidates — no extra LLM call.
    public string? ClarificationQuestion{get;init;}
    public string? ClarificationTarget{get;init;}
    public IReadOnlyCollection<string> ClarificationOptions{get;init;}=[];
    // V2.8.4 Clarification Intelligence: recognition-based structured choices — the user recognizes
    // a DESCRIPTION ("business banking / fintech for startups") instead of recalling a legal name.
    // Includes an OTHER escape hatch. Rendered as clickable options; natural-language answers remain
    // fully supported through ClarificationAnswer.
    public IReadOnlyCollection<WideClarificationOptionDto> ClarificationOptionItems{get;init;}=[];
    // V2.8.4 intent telemetry: Shannon entropy (normalized 0..1) over the top candidates' composite
    // scores — the measurable "which one does the USER mean?" uncertainty. Clarification Gain =
    // IntentEntropy(before question) − IntentEntropy(after answer), diffable across the two
    // executions of a clarification round.
    public decimal? IntentEntropy{get;init;}
    // V2.8.4: the winning ClarificationValue (separation × answerability) behind the selected target.
    public decimal? BestClarificationValue{get;init;}
    // V2.8.5 Clarification Gain: PriorIntentEntropy − IntentEntropy — the measured intent-side
    // uncertainty reduction produced by the user's clarification answer. Null on first executions.
    public decimal? ClarificationGain{get;init;}
    // V2.8.5: which ask/answer round produced this execution (0 = original question).
    public int ClarificationRound{get;init;}
    // V2.9 Answer Composer: presentation contract derived DETERMINISTICALLY from the Candidate ×
    // Branch outcome — the UI renders this instead of rediscovering the reasoning. Null when no
    // candidate competition ran (LLM-only mode or zero candidates).
    public WideAnswerContext? AnswerContext{get;init;}
    // V3.0 Evidence-Guided Adaptive Narrowing: per-round deterministic narrowing audit — how the
    // reasoning space, candidate space, and unresolved uncertainty changed, with every state
    // transition and its evidence-based reason. Empty when narrowing is disabled or no rounds ran.
    public IReadOnlyCollection<WideNarrowingIterationDto> NarrowingIterations{get;init;}=[];
    // V3.0: the final directional statement of the run (NARROWING/STABLE/EXPANSION/REOPENED/CONVERGED).
    public string? FinalNarrowingTrend{get;init;}
    // Phase 2a Challenge-the-Winner (WATCH MODE): audit-only adversarial assessment recorded when the
    // top two candidates finished close. NEVER changes the winner, ranking, confidence, or answer.
    // Null when the round is disabled (default), the margin is wide, or the assessment failed soft.
    public WideChallengeOutcomeDto? ChallengeOutcome{get;init;}
    // POLOXI ABV (Actionable Business Value): advisory next-action layer computed AFTER convergence.
    // The LLM proposes intent only; impact/urgency/owner/action resolve deterministically from a
    // database-backed Domain Pack, each with provenance. Null when ABV was not run (LLM-only mode,
    // clarification gate, non-converged interpretation, or fail-soft error) — never blocks the answer.
    public WideAbvActionDto? AbvAction{get;init;}
    // V3.17 Deliverable Synthesis: deterministic structured deliverable for RESOLUTION answers and
    // no-candidate fallbacks. Converts grounded analysis into a human-ready verdict (determinacy,
    // best-supported reason, blocking inputs, citations) instead of bare interpretive prose. Null
    // when synthesis is disabled or the answer kind is served by another composer (ranking/grouped).
    public WideResolutionDeliverableDto? ResolutionDeliverable{get;init;}
    // Legal Answer Composer output (presentation ONLY, legal context + POLOXI engine). The senior-
    // attorney-style rendering of the decision POLOXI already made. Null for non-legal context, LLM-only
    // mode, or when the deterministic output guard rejected the composed answer — in every null case the
    // standard POLOXI answer is shown instead. Never influences ranking, confidence, or persistence.
    public WideLegalAnswerDto? LegalAnswer{get;init;}
    // POLOXI computation details for the Candidate Competition UI. DB-backed: the composite-score
    // dimension weights and the algorithm version are read from Core.ConfigurationSetting (platform
    // defaults match the deterministic DecisionCoreMath constants). Null when the config read failed
    // soft \u2014 the UI then omits the computation-details tile rather than fabricating constants.
    public WidePoloxiComputationDetailsDto? PoloxiComputationDetails{get;init;}
    // Candidate Landscape Narrative Composer output (PRESENTATION ONLY). A single fail-soft LLM pass that
    // explains the WHOLE candidate competition as one coherent system and produces an individualized
    // narrative for every candidate (why it occupies its position, what differentiates it, what weakens
    // it, what could change it). POLOXI remains the sole owner of ranking/scoring/uncertainty; this layer
    // never changes the decision state. Null for non-legal context, zero candidates, or a fail-soft error.
    public WideCandidateLandscapeDto? CandidateLandscape{get;init;}
    // Enterprise Search Quality Indicator: per-result quality assessment (A-E grade + composite score +
    // weighted factor breakdown + model-appropriateness suggestions). DB-backed rubric (0475); computed
    // fail-soft after the pipeline completes. Null when scoring is disabled or failed soft (UI then omits
    // the indicator rather than fabricating a grade). Never influences ranking, confidence, or the answer.
    public SearchQualityAssessmentDto? QualityAssessment{get;init;}
}
// POLOXI computation-details projection for the Candidate Competition tab. Every value is DB-backed
// (Core.ConfigurationSetting) so the UI never hardcodes scoring weights or the algorithm version.
// The composite score = WeightLegal\u00B7L + WeightFact\u00B7F + WeightEvidence\u00B7E + WeightAuthority\u00B7A +
// WeightVerification\u00B7V (weights normalized to sum 1). CertaintyCeilingFormula/UncertaintyFormula/
// MarginFormula/InformationValueFormula/RecompetitionNote are human-facing descriptions of the
// deterministic POLOXI Core math already applied \u2014 presentation only, never a scoring input.
public sealed record WidePoloxiComputationDetailsDto(
    decimal WeightLegal,
    decimal WeightFact,
    decimal WeightEvidence,
    decimal WeightAuthority,
    decimal WeightVerification,
    string AlgorithmVersion,
    string CertaintyCeilingFormula,
    string UncertaintyFormula,
    string MarginFormula,
    string InformationValueFormula,
    string RecompetitionNote);
// V3.17 Deliverable Synthesis projection. Purely deterministic: assembled from the query contract,
// grounded evidence, external knowledge, and uncertainty metrics already computed by the pipeline.
// DeterminacyCode is one of RESOLVED (a concrete outcome is supported), PARTIAL (some inputs present
// but the outcome cannot be fully computed), or BLOCKED (required inputs are missing). BlockingInputs
// lists the missing or unresolved facts/rules that prevent a full resolution; Citations reference the
// grounded evidence/external snippets that support the reason.
public sealed record WideResolutionDeliverableDto(
    string DeterminacyCode,
    string Headline,
    string? Outcome,
    string Reason,
    IReadOnlyCollection<string> BlockingInputs,
    IReadOnlyCollection<WideResolutionCitationDto> Citations,
    decimal Confidence,
    decimal EvidenceCoverage,
    decimal RemainingUncertainty)
{
    // V3.18 Resolution Deepening (R+1 Decisive Sub-Resolution). Populated ONLY when the bounded
    // RESOLUTION-only deepening pass fires (EnableResolutionDeepening + strict-conjunction trigger):
    // the outcome-determining discriminators the surviving proposition still bundles ("if X or Y or Z"),
    // each scored through the existing Candidate x Branch path. Empty for every run that does not deepen,
    // so current behavior is bit-identical while the feature is off or the trigger is not met.
    public IReadOnlyCollection<WideResolutionConditionDto> DecisiveConditions{get;init;}=[];
}

// V3.18 A single outcome-determining discriminator extracted from a bundled resolution proposition.
// Description is the decisive condition in plain terms; Support is its normalized evidence/reasoning
// backing (0..1); SourceCode is EVIDENCE (grounded), INTERPRETIVE (model reasoning), or UNRESOLVED.
public sealed record WideResolutionConditionDto(string ConditionCode,string Description,decimal Support,string SourceCode);

// A single supporting reference behind a resolution deliverable. SourceCode is ENTERPRISE (grounded
// enterprise evidence) or EXTERNAL (live web snippet); NavigationRoute/Url is optional.
public sealed record WideResolutionCitationDto(string SourceCode,string Title,string? Detail,string? Reference);

// Legal Answer Composer (presentation ONLY). This is the senior-attorney-style rendering of the
// decision POLOXI already made — it introduces NO new reasoning, NO new authorities, and NEVER
// changes the POLOXI conclusion. It is produced by one fast LLM call AFTER convergence and gated by a
// deterministic output guard: if the composer cites an authority POLOXI did not verify or contradicts
// the POLOXI conclusion, the whole composed answer is discarded and the standard POLOXI answer stands.
// Null whenever the composer did not run (non-legal context, LLM-only mode) or failed the guard.
public sealed record WideLegalAnswerDto(
    string Conclusion,
    string Analysis,
    IReadOnlyCollection<WideLegalAuthorityDto> KeyAuthorities,
    string Application,
    string? Counterargument,
    string? RemainingUncertainty,
    // The single missing fact most likely to reverse the conclusion — POLOXI's ambiguity discipline
    // surfaced in attorney terms ("this is the leading conclusion, and this is what could change it").
    string? DecisiveMissingFact,
    string BottomLine);

// A single authority cited by the Legal Answer Composer. Name/Reference must match an authority POLOXI
// already verified (present in the verified external-knowledge set); Relevance is the plain-language
// reason it supports the conclusion. The output guard rejects the composed answer if Name is not a
// verified authority.
//   LinkedMatterPassage: the exact matter passage this authority grounds (a matter factor, profile
//     detail, evidence line, or proposition quoted verbatim from the supplied matter context). Rendered
//     SIDE BY SIDE with the authority relevance. Nullable/defaulted = backward-compatible with persisted
//     JSON and degrades to "no matching matter passage" rather than fabricating a link.
public sealed record WideLegalAuthorityDto(string Name,string Relevance,string? Reference)
{
    public string? LinkedMatterPassage{get;init;}
}

// \u2500\u2500 Candidate Landscape Narrative Composer (PRESENTATION ONLY) \u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500\u2500
// One coherent explanation of the WHOLE candidate competition plus an individualized narrative for every
// candidate. Every field is prose/label the UI renders directly; nothing here is a score or a ranking.
// POLOXI already decided \u2014 this layer only communicates WHY the landscape has its shape and WHAT could
// change it. PresentationState distinguishes an authoritative competition from a provisional/interpretive
// read so the UI chooses the correct vocabulary (leader vs leading interpretation).
public sealed record WideCandidateLandscapeDto(
    string? AnalysisRunId,
    string PresentationState,          // INTERPRETIVE | COMPETED | BLOCKED | OTHER
    string? ExecutiveSynthesis,
    IReadOnlyCollection<string> PrincipalDiscriminators,
    IReadOnlyCollection<string> MaterialUnknowns,
    IReadOnlyCollection<WideCandidateNarrativeDto> Candidates);

// One candidate's narrative within the landscape. OverviewHeadline/OverviewNarrative feed the Overview
// card (the 55\u201390 word card narrative); FullAnalysis carries the deeper sections rendered later on the
// View Full Analysis page. Null fields degrade gracefully in the UI.
public sealed record WideCandidateNarrativeDto(
    string? CandidateId,
    string CandidateName,
    string PresentationRole,           // LEADING_INTERPRETATION | COMPETING_INTERPRETATION | AUTHORITATIVE_LEADER | COMPETED_CANDIDATE | OTHER
    string? OverviewHeadline,
    string OverviewNarrative,
    IReadOnlyCollection<WideCandidateDriverDto> KeyDrivers,
    string? PrimaryRiskLabel,
    string? PrimaryRiskReason,
    string? StrongestAlternativeName,
    string? StrongestAlternativeDiscriminator,
    WideCandidateFullAnalysisNarrativeDto? FullAnalysis)
{
    // Advisory Domain Pack outcome mapping (UseDomainPack only). The LLM outcome card keeps its own
    // scored identity; this carries the zero-or-more canonical Domain Pack OutcomeCandidates it maps to
    // by legal MEANING, resolved to (code + name) from the DB-backed pack. Presentation/routing ONLY:
    // never scores, ranks, selects, eliminates, or establishes eligibility. Empty when nothing fits.
    public IReadOnlyCollection<WideCandidateOutcomeMappingDto> MappedOutcomes { get; init; } = [];
}

// One resolved advisory Domain Pack outcome mapping: the canonical OutcomeCode plus its DB-backed Name.
// Rendered as a subordinate line under the LLM outcome card. Advisory/presentation only.
// RoleCode (PATHWAY = prospective resolution; ASSERTED_HISTORICAL = possibly-completed status that must be
// verified before it can be treated as an established resolution) and RequiresVerification carry the
// authoritative DB-backed lifecycle so the card can lead with "Prospective pathway" vs "Historical status
// — verification required" without the Web layer inventing the distinction. Both are optional and default
// to a prospective interpretation so non-pack/legacy mappings are byte-for-byte unchanged.
public sealed record WideCandidateOutcomeMappingDto(string OutcomeCode, string Name, string? RoleCode = null, bool RequiresVerification = false);

// A single decision-material driver for a candidate (label + plain-language reason it matters).
public sealed record WideCandidateDriverDto(string Label,string? Reason);

// Deep, per-candidate narrative for the View Full Analysis page. Each section is a single prose block
// composed in the SAME landscape pass so sections stay cross-candidate consistent.
public sealed record WideCandidateFullAnalysisNarrativeDto(
    string? ExecutiveAssessment,
    string? WhyCurrentPosition,
    string? EvidenceAndAuthorityPosition,
    string? ComparisonWithStrongestAlternative,
    string? StrongestCaseAgainst,
    string? MaterialUncertainty,
    string? WhatStrengthensCandidate,
    string? WhatWeakensCandidate,
    string? WhatCouldChangePosition,
    string? NextBestInformation,
    string? CurrentDecisionPosition);

// On-demand, attorney-style decision memorandum composed by a DEDICATED metered LLM call (distinct from
// the per-run Candidate Landscape pass). Built from the full persisted run context — matter, leading and
// competing outcomes, admitted evidence, proposed authorities, readiness and dependencies. Advisory and
// presentation only: it is a working assessment, never a filed legal conclusion. Every section is prose.
public sealed record DecisionMemoDto(
    string MatterTitle,
    string LeadingOutcome,
    string ReadinessLabel,
    bool AttorneyReady,
    string Issue,                                   // The decision question framed as a legal issue.
    string ShortAnswer,                             // The provisional bottom line with its stated caveats.
    string Analysis,                                // The reasoned analysis across competing outcomes.
    string EvidenceAndAuthority,                    // What the admitted evidence and authorities establish / lack.
    IReadOnlyCollection<string> Risks,              // The principal risks and counter-positions.
    IReadOnlyCollection<string> OpenItems,          // Operative claims / motion evidence / authority / dependencies unresolved.
    IReadOnlyCollection<string> RecommendedNextSteps,
    string Disclaimer,                              // The honest "not a filed conclusion" framing.
    string? ModelCodeUsed);

// POLOXI ABV display projection. Every business value carries a provenance source code
// (DERIVED / EVIDENCE / BUSINESS_POLICY / DOMAIN_CONFIG). Unsupported values (exposure, SLA, owner)
// stay null by design rather than being fabricated. ExecutionAllowed is always false in phase 1
// (review-only); HumanApprovalRequired is always true.
public sealed record WideAbvActionDto(
    string StatusCode,
    string ActionabilityStatusCode,
    bool ExecutionAllowed,
    bool HumanApprovalRequired,
    string? IntentCode,
    string? IntentName,
    string? IntentRationale,
    string? IntentSourceCode,
    string? ImpactTierCode,
    string? MetricAtRisk,
    decimal? EstimatedExposure,
    string? ImpactSourceCode,
    string? PriorityCode,
    int? SlaHours,
    string? UrgencyPolicyCode,
    string? UrgencySourceCode,
    string? OwnerRole,
    string? OwnerSourceCode,
    string? ActionCode,
    string? NextStep,
    string? ExecutionSourceCode,
    string? PlaybookCode,
    string? FailureMessage);

public sealed record WideAmbiguityGroupDto(Guid RootWideBranchId,string GroupCode,string DisplayName,string Interpretation,decimal Confidence,string? SafetyRiskCode,string? AnswerKindCode,string? CandidateKindCode)
{
    public decimal InterpretationPrior{get;init;}
    public decimal EvidenceSupport{get;init;}
    public decimal PoloxiConfidence{get;init;}
    public IReadOnlyCollection<WideBranchDto> Branches{get;init;}=[];
    public IReadOnlyCollection<WideInterpretiveResultDto> InterpretiveResults{get;init;}=[];
    public IReadOnlyCollection<WideCandidateDto> Candidates{get;init;}=[];
    public IReadOnlyCollection<PoloxiEvidenceDto> Evidence{get;init;}=[];
    public IReadOnlyCollection<WideExternalKnowledgeSnippet> ExternalKnowledge{get;init;}=[];
    public string? Summary{get;init;}
}

// Phase 2a Challenge-the-Winner (WATCH MODE): the adversarial assessment outcome. VerdictCode is one
// of WideChallengeVerdicts; Margin is the leader-vs-runner-up composite margin that triggered the
// round. Audit-only: persisted on the execution and returned for display, never acted on.
public sealed record WideChallengeOutcomeDto(string ChallengedCandidate,string ChallengerCandidate,decimal Margin,string VerdictCode,string Rationale,string? SuggestedWinner);

public static class WideChallengeVerdicts
{
    public const string Upheld="UPHELD";                       // challenge found no credible case against the leader
    public const string Weakened="WEAKENED";                   // credible concerns found but not enough to overturn
    public const string OverturnSuggested="OVERTURN_SUGGESTED";// challenge argues the runner-up should win (watch-only; never applied)
}

// V2.9 response modes: the Uncertainty Router controls PRESENTATION, not only reasoning.
public static class WideResponseModes
{
    public const string Answer="ANSWER";                              // decisive winner → direct answer UX
    public const string AnswerWithRefinement="ANSWER_WITH_REFINEMENT";// close ranking → ranking + optional preference UX
    public const string ClarificationRequired="CLARIFICATION_REQUIRED";// intent gap → candidate-choice UX
    public const string LimitedEvidence="LIMITED_EVIDENCE";           // weak grounding → answer + evidence warning UX
}

// V2.9 Answer Composer contract: the structured POLOXI outcome the presentation layer communicates.
// Everything here is computed deterministically from candidates, branch scores, and telemetry —
// the presentation layer never reranks, invents evidence, or resolves uncertainty POLOXI did not.
public sealed record WideAnswerContext(string ResponseMode,string ConfidenceLabel,string ConfidenceNarrative)
{
    // V3.14 renderer contract: the UI/API can choose the correct presentation without re-inferring intent.
    public string? AnswerKindCode{get;init;}
    public string? CandidateKindCode{get;init;}
    public string? OutputShape{get;init;}
    public string? TargetObject{get;init;}
    public IReadOnlyCollection<string> PresentationGuidance{get;init;}=[];
    // The winning candidate's name (deterministic final ranking #1). Null in clarification mode.
    public string? WinnerDisplayName{get;init;}
    // Winner's strongest decision dimensions with scores, best first (why it won).
    public IReadOnlyCollection<WideDimensionScoreDto> WinnerStrengths{get;init;}=[];
    // Winner's weakest decision dimensions with scores (honest trade-offs).
    public IReadOnlyCollection<WideDimensionScoreDto> WinnerWeaknesses{get;init;}=[];
    // Per-candidate ranking-card summaries: best-for dimension and main trade-off dimension.
    public IReadOnlyCollection<WideCandidateSummaryDto> CandidateSummaries{get;init;}=[];
    // Deterministic winner-vs-runner-up contrasts ("why Raleigh beat Charlotte").
    public IReadOnlyCollection<WideCandidateContrastDto> CandidateContrasts{get;init;}=[];
    // Dimensions whose weighting could change the ranking (highest cross-candidate separation) —
    // rendered as "This ranking could change if..." personalization chips.
    public IReadOnlyCollection<string> ChangeableDimensions{get;init;}=[];
    // V2.9.2 Output Contract Validation: deterministic post-competition check that the delivered
    // ranking satisfies the query contract (requested count, entity list size). Never hidden —
    // a shortfall is disclosed instead of silently under-delivering.
    public WideOutputContractResultDto? OutputContract{get;init;}
    // V2.9.2 Single Ranking-Changing Uncertainty: the ONE unresolved decision dimension most
    // likely to change #1, with the candidate most likely to replace it. Zero-LLM, computed from
    // the Candidate × Branch matrix; null when the winner's lead is decisive.
    public WideRankingChangeDriverDto? RankingChangeDriver{get;init;}
}

// V2.9.2: deterministic output-contract compliance result. RequestedCount is the explicit count
// from the query contract ("top 10"); DeliveredCount is the number of non-violating ranked
// candidates actually produced. IsSatisfied is false on any shortfall so the UI can disclose it.
public sealed record WideOutputContractResultDto(int RequestedCount,int DeliveredCount,bool IsSatisfied)
{
    // True when a relaxed-discovery recovery competition was attempted to close the shortfall.
    public bool RecoveryAttempted{get;init;}
}

// V2.9.2: the single highest-impact unresolved dimension. DimensionName is the decision dimension
// where the runner-up most out-scores (or is least behind) the winner relative to the winner's
// composite lead; ChallengerDisplayName is the candidate most likely to become #1 if that
// dimension resolves against the winner. MarginPoints is the winner-vs-challenger composite gap.
public sealed record WideRankingChangeDriverDto(string DimensionName,string ChallengerDisplayName,decimal MarginPoints)
{
    // Winner's and challenger's evidence scores on the driving dimension (UI context).
    public decimal? WinnerScore{get;init;}
    public decimal? ChallengerScore{get;init;}
}

// V2.9: one decision dimension with the candidate's evidence score on it.
public sealed record WideDimensionScoreDto(string DimensionName,decimal Score);

// V2.9: ranking-card summary — the candidate's best dimension and its weakest (main trade-off).
public sealed record WideCandidateSummaryDto(string DisplayName,decimal CompositeScore,string? BestForDimension,string? TradeOffDimension)
{
    // Evidence scores behind the best-for / trade-off dimensions so the UI can show the actual
    // data value ("Quality of life 92%"), not just the dimension name.
    public decimal? BestForScore{get;init;}
    public decimal? TradeOffScore{get;init;}
    // V2.9.1 human-facing signals derived from retrieved evidence (never invented): a short
    // buyer-facing "best for" phrase, praise themes, and complaint/watch-out themes. The raw
    // dimension names/scores above remain the deterministic fallback and tooltip layer — the
    // lowest branch score is NOT automatically a negative, so themes replace "Trade-off" text
    // whenever grounded insight exists.
    public string? BestFor{get;init;}
    public IReadOnlyCollection<string> PraisedFor{get;init;}=[];
    public IReadOnlyCollection<string> WatchOutFor{get;init;}=[];
    // V2.9.4 support tier (STRONG/MODERATE/LIMITED) so the ranking card discloses which results
    // are strongly supported versus provisional — completeness with transparency.
    public string SupportTierCode{get;init;}="STRONG";
}

// V2.9: deterministic contrast between the winner and a close alternative — the dimensions where
// the winner led and where the alternative led, from the same Candidate × Branch matrix.
public sealed record WideCandidateContrastDto(string AlternativeDisplayName,decimal AlternativeScore,IReadOnlyCollection<string> WinnerLeadsOn,IReadOnlyCollection<string> AlternativeLeadsOn);

// V2.8.4 Clarification Intelligence: one recognition-based clarification choice. Label is
// description-first (candidate's evidence-backed detail) because users searching a bare name
// often do not recognize the legal name — recognition beats recall.
// V3.2.1: Label is what the user SEES (evidence-backed description); Value is what is SUBMITTED as the
// clarification answer (the concise candidate name, so the continuation constraint stays clean). The
// OTHER escape hatch uses Key=OTHER and a null Value: the continuation re-runs without a fake constraint.
public sealed record WideClarificationOptionDto(string Key,string Label,string? Value=null);

// V2.1 Query Contract: separates hard constraints from ambiguous concepts so POLOXI only branches ambiguity.
public sealed record WideQueryContract(string? EntityType,string? GeographicConstraint,int? RequestedCount,string? RankingConcept,IReadOnlyCollection<string> HardConstraints,IReadOnlyCollection<string> AmbiguousConcepts,IReadOnlyCollection<string> OutputRequirements)
{
    // V3.1 answer-kind routing: broad output mode. Null degrades to the pre-V3.1 heuristics.
    public string? AnswerKind{get;init;}
    // V3.13 candidate contract: what kind of item is allowed to compete. This prevents entity-ranking
    // validation from accepting artifacts when the user asked for a fix, diagnosis, plan, or procedure.
    public string? CandidateKind{get;init;}
    // V3.14 contract-first layer fields. These define the playing field before MECE decomposition runs.
    public string? Intent{get;init;}
    public string? TargetObject{get;init;}
    public IReadOnlyCollection<string> RequiredTerms{get;init;}=[];
    public IReadOnlyCollection<string> ExcludedTerms{get;init;}=[];
    public IReadOnlyCollection<string> AmbiguousTerms{get;init;}=[];
    public string? SafetyRiskCode{get;init;}
    public string? OutputShape{get;init;}
    // V3.13 ambiguity-first contract: when the main object/action has materially different domain senses
    // and the query does not resolve them, POLOXI asks before ranking or enumerating.
    public bool RequiresClarification{get;init;}
    public string? ClarificationQuestion{get;init;}
    public string? ClarificationTarget{get;init;}
    public IReadOnlyCollection<string> ClarificationOptions{get;init;}=[];
    public bool IsSafetySensitive{get;init;}
}

// V2.1 candidate competition: a candidate with its composite score and per-branch evidence scores.
public sealed record WideCandidateDto(Guid WideCandidateId,int RankNumber,string DisplayName,string? Detail,decimal CompositeScore,IReadOnlyCollection<WideCandidateBranchScoreDto> BranchScores)
{
    // Share of surviving interpretation dimensions this candidate has evidence scores for.
    // Low coverage means the candidate may look strong only because data is missing.
    public decimal EvidenceCoverage{get;init;}
    // True when the candidate failed a hard query constraint and was ruled out (kept visible, never hidden).
    public bool IsConstraintViolation{get;init;}
    // V2.6 Candidate Quality: coverage-scaled dimension performance — "how good is this candidate?".
    // Never reduced by evidence weakness; weak evidence lowers EvidenceConfidence instead.
    public decimal QualityScore{get;init;}
    // V2.6 Evidence Confidence: "how well can we support that quality claim?" — deterministic, driven
    // by independent-source diversity and mention support. Affects confidence, never quality.
    public decimal EvidenceConfidence{get;init;}
    // V2.9.3 admission provenance: NORMAL = passed the standard cross-dimensional support gate;
    // RECOVERY = qualified only through the recovery-pass support calculation (interpretive
    // dimensions + independent evidence hosts, both distinct). requiredSupport itself is NEVER
    // lowered — recovery only recognizes additional independent support the normal discovery
    // path did not fully credit.
    public string AdmissionModeCode{get;init;}="NORMAL";
    // V2.9.4 tiered admission: the requested result count is honored whenever enough plausible,
    // evidence-backed candidates exist — weaker-but-valid candidates are ADMITTED with a lower
    // support tier instead of being silently dropped. The invariant is transparency, not exclusion:
    // never hide weaker evidence just to satisfy Top N, and never invent unsupported candidates.
    //   STRONG   = passes the standard cross-dimensional support gate (>=2 interpretation dimensions
    //              or equivalent host-attested support).
    //   MODERATE = combined distinct interpretive dimensions + distinct independent evidence hosts
    //              meets the required support (e.g., 1 dimension + >=1 independent host, or >=2 hosts).
    //   LIMITED  = at least one credible support signal (one dimension or one host) and passes
    //              all hard constraints.
    // Zero-support names are still excluded — tiers disclose weakness, they never admit inventions.
    public string SupportTierCode{get;init;}="STRONG";
    // Distinct interpretive dimensions naming this candidate (repeats within one branch count once).
    public int InterpretiveSupportCount{get;init;}
    // Distinct independent evidence hosts attesting this candidate (repeat articles from one host count once).
    public int EvidenceHostSupportCount{get;init;}
    // Total support credited at admission time (interpretive + hosts in recovery; capped host/interpretive rule in normal).
    public int TotalSupportCount{get;init;}
    // Advisory, model-generated time-to-resolution band for this outcome (e.g. "3–6 months"). Optional:
    // null when the pipeline did not produce an estimate; the UI shows an em dash and never fabricates one.
    public string? EstimatedResolutionLabel{get;init;}
    // Advisory, model-generated relative cost band for this outcome (e.g. "Lower", "Higher"). Optional
    // in the same way as EstimatedResolutionLabel — advisory only, never a scoring criterion.
    public string? EstimatedCostBand{get;init;}
    // Decision contract membership (migration 0451). Identifies the independent decision landscape this
    // candidate competes within (PROCEDURAL_DISPOSITION | MATTER_RESOLUTION | ...). Null = legacy/default
    // landscape. Relative-support denominators and runner-up margins are scoped per DecisionContractCode so
    // incompatible dispositions (e.g. plaintiff verdict vs voluntary dismissal) never share one denominator.
    public string? DecisionContractCode{get;init;}
    // Essential-evidence readiness gate (migration 0451, table
    // Legal_DecisionDomainPackOutcomeCandidateEvidenceRequirement). This separates SCORED coverage (how well
    // the candidate performs across decision-factor axes) from VERIFIED evidence coverage (whether the
    // gating evidence a tribunal would require to actually reach this outcome is present in the matter).
    // RequiredCount is the number of essential requirements configured for this candidate's outcome;
    // SatisfiedCount is how many are presently evidenced; MissingEssentialEvidence lists the human labels of
    // the unmet gating requirements. IsDecisionReady is true when there are no unmet essential requirements
    // (and always true for candidates with no configured essential evidence, e.g. legacy C1-C9), so a
    // high-scoring candidate that is not yet decision-ready is disclosed rather than silently presented as
    // final. Advisory only: readiness never alters the composite score.
    public int EssentialEvidenceRequiredCount{get;init;}
    public int EssentialEvidenceSatisfiedCount{get;init;}
    public IReadOnlyCollection<string> MissingEssentialEvidence{get;init;}=[];
    public bool IsDecisionReady{get;init;}=true;
}

public sealed record WideCandidateBranchScoreDto(string BranchDisplayName,decimal EvidenceScore)
{
    // V3.5 hierarchical roll-up: when the dimension had scored child branches, EvidenceScore is the
    // blended roll-up and DirectScore preserves the model's flat parent-level judgment for disclosure.
    public decimal? DirectScore{get;init;}
    // Child (next-level) branch scores that fed the roll-up, with each child's PoloxiConfidence weight.
    public IReadOnlyCollection<WideCandidateChildScoreDto> ChildScores{get;init;}=[];
}

public sealed record WideCandidateChildScoreDto(string BranchDisplayName,decimal EvidenceScore,decimal Confidence);

public sealed record WideExternalReferenceDto(string Title,string Url,string Source,string Summary,string BranchDisplayName);

// V3.20: an AI-proposed primary legal authority used ONLY as a retrieval lead. These are NEVER evidence.
// Displayed in a distinctly-labeled, non-evidence UI panel so users can see what the model suggested and
// which suggestions were subsequently confirmed by an admitted external source.
//   Name/Kind/Relevance: the model's proposal (Kind = Case/Statute/Regulation).
//   VerificationStatus: VERIFIED  = a retrieved external source passed the identity gate for this authority;
//                       UNVERIFIED = the lead produced no admitted source (remains an unconfirmed suggestion).
public sealed record WideProposedAuthorityDto(string Name,string Kind,string Relevance,string VerificationStatus)
{
    // Source link for the authority. Populated only from a retrieved snippet whose identity matched the
    // authority (admitted snippet preferred); never synthesized, so a null Url simply renders no link.
    public string? Url{get;init;}
}

public sealed record WideInterpretiveResultDto(string BranchDisplayName,string Interpretation,decimal Confidence,IReadOnlyCollection<WideInterpretiveResultItemDto> Items)
{
    // STABLE: durable knowledge. TIME_SENSITIVE: prices, rates, rankings, availability - figures may be outdated.
    public string DataVolatility{get;init;}="STABLE";
    // True when the result set was composed from live external retrieval (Stage 2.5), not LLM recall.
    public bool IsExternallyGrounded{get;init;}
    // Branch lifecycle state of the source branch (ACTIVE/SECONDARY/DORMANT) so the UI can render
    // not-prioritized interpretations as secondary-importance results instead of hiding them.
    public string BranchStateCode{get;init;}=WideBranchStates.Active;
    // Hierarchy level of the source branch (0 when the branch could not be resolved).
    public int LevelNumber{get;init;}
    // Origin of the Confidence value shown next to each L1/L2/L3 result:
    //   POLOXI = resolved to a scored hierarchy branch (interpretation prior blended with evidence support).
    //   LLM    = no branch matched; falls back to the raw single-shot LLM answer confidence.
    public string ScoreSource{get;init;}="LLM";
}

public sealed record WideInterpretiveResultItemDto(int RankNumber,string Name,string Detail,decimal? Score=null)
{
    // Generic, open-ended facet bag (e.g. date, location, premium, jurisdiction). Kept as an ordered
    // name/value list so ENRICH follow-ups can attach ANY requested attribute without new DTO fields,
    // and so the UI renders whatever facets are present. Nullable/defaulted = backward compatible with
    // previously persisted JSON that has no attributes.
    public IReadOnlyCollection<WideResultItemAttributeDto> Attributes{get;init;}=[];
}

public sealed record WideResultItemAttributeDto(string Label,string Value);

// Follow-up intent taxonomy. A continuation (clarification/free-text follow-up) is not always a
// narrowing constraint: the user may want the SAME result set transformed in place. Classifying the
// follow-up lets the pipeline either re-derive (NARROW/RERANK) or transform prior results (ENRICH/EXPLAIN)
// instead of blindly appending every answer as a hard constraint.
//   NARROW  - adds a filtering constraint; re-run the pipeline reweighted (legacy fusion path).
//   RERANK  - reorders/reprioritizes the existing items by a stated preference; re-run reweighted.
//   ENRICH  - attaches additional attributes/facets (e.g. "add date and location") to existing items
//             WITHOUT changing their identity or order.
//   EXPLAIN - elaborates/justifies existing items (e.g. "why these?") WITHOUT changing their identity/order.
//   PIVOT   - keeps the SAME entity universe (the prior candidate set) but asks a NEW ranking question
//             over it (e.g. prior "most expensive city" then "which is cheapest" / "best for family").
//             This is NOT a narrowing constraint: fusing it onto the parent query produces a
//             contradictory blend, so PIVOT re-runs the pipeline scoped to the prior entities with the
//             new objective, regenerating the headline/answer/groups bound to the pivot prompt.
//   RESET   - abandons the prior thread ("disregard previous thread", "start over", "new search"): the
//             continuation becomes a NEW ROOT (no parent, round 0) while the transcript keeps prior turns.
public enum WideFollowUpIntent
{
    Narrow = 0,
    Rerank = 1,
    Enrich = 2,
    Explain = 3,
    Pivot = 4,
    Reset = 5
}

// Classifier output: the resolved intent plus the optional facet labels an ENRICH follow-up requested
// (e.g. ["date","location"]). Confidence lets the router fall back to the legacy NARROW path when the
// classifier is unsure. RawReason is diagnostic only.
public sealed record WideFollowUpClassification(WideFollowUpIntent Intent,decimal Confidence)
{
    public IReadOnlyCollection<string> RequestedFacets{get;init;}=[];
    public string? RawReason{get;init;}
}

// Transform request for the in-place (ENRICH/EXPLAIN) path: carries the classified intent, the user's
// follow-up answer text, the requested facets, and the prior interpretive results to transform. The
// transform MUST preserve each item's RankNumber/Name identity and ordering - it only augments
// Attributes (ENRICH) or Detail (EXPLAIN).
public sealed record WideFollowUpTransformRequest(
    WideFollowUpIntent Intent,
    string FollowUpText,
    IReadOnlyCollection<string> RequestedFacets,
    IReadOnlyCollection<WideInterpretiveResultDto> PriorResults);

public sealed record WideActionSuggestionDto(string DisplayName,string NavigationRoute,string Rationale);

// Wide pipeline configuration loaded from Core.ConfigurationSetting (DB is the source of truth).
public sealed record WideConfiguration(decimal TargetConfidence,decimal MinimumBranchConfidence,int MaximumBranchesPerLevel,int AbsoluteDepthCeiling,int MaximumTotalLlmCalls)
{
    // V2.1 thresholds and weights (DB-seeded; see migration 0146).
    public decimal SecondaryBranchThreshold{get;init;}=.35m;
    public decimal DormantBranchThreshold{get;init;}=.20m;
    public decimal PriorWeight{get;init;}=.45m;
    public decimal EvidenceWeight{get;init;}=.55m;
    // V3.4 evidence-support calibration (DB-seeded; see migration 0163). Defaults preserve the
    // original hardcoded curve: enterprise = min(ceiling, base + increment*(count-1));
    // external = maxScore * min(1, base + increment*matchedCount).
    public decimal EnterpriseSupportBase{get;init;}=.50m;
    public decimal EnterpriseSupportIncrement{get;init;}=.20m;
    public decimal EnterpriseSupportCeiling{get;init;}=.90m;
    public decimal ExternalSupportBase{get;init;}=.60m;
    public decimal ExternalSupportIncrement{get;init;}=.10m;
    // V3.19 Graded legal evidence (DB-seeded; see migration 0186). The legal retrievers
    // (CourtListener/GovInfo/eCFR/Cornell) do not return a provider relevance score, so a retrieved,
    // identity-verified legal snippet would otherwise contribute 0 (Score*support == 0) and collapse
    // evidence confidence to 0% even when authoritative sources were admitted. These knobs replace the
    // missing provider score with a deterministic, graded relevance: a retrieval floor for an admitted
    // legal snippet, blended by proposition support (retrieved-but-off-topic < on-point), and promoted
    // for authoritative statutes/regulations over case law. Non-legal (web) snippets keep their real
    // provider score and are unaffected. Defaults are calibrated to restore graded support, not binary.
    public decimal LegalRetrievalRelevanceFloor{get;init;}=.60m;
    public decimal LegalSupportFloor{get;init;}=.50m;
    public decimal AuthoritativeSourceBonus{get;init;}=.15m;
    // V3.x Corpus→branch attachment gate (DB-seeded; key Intelligence.SearchWide.CorpusBranchMinOverlap).
    // Minimum fraction of a branch's significant tokens that must also appear in a corpus proposition
    // before that proposition is credited to the branch. Replaces the previous hardcoded ">0" gate (any
    // single shared token credited the branch), which caused false positives from incidental token
    // overlap. Range 0..1; default .34 requires roughly a third of the branch's tokens to match.
    public decimal CorpusBranchMinOverlap{get;init;}=.34m;
    // Optional semantic (embedding cosine) corpus→branch attachment, OR-combined with the lexical
    // overlap gate above so paraphrased propositions the lexical path misses can still attach
    // (DB-seeded; key Intelligence.SearchWide.EnableCorpusSemanticAttachment / CorpusBranchMinSemanticSimilarity).
    // OFF by default: it adds a metered embedding call per matter-scoped run and changes which evidence
    // scores, so it is enabled per-tenant only after measurement. When off (or on failure), attachment
    // behaves exactly like the lexical-only gate. Threshold is cosine mapped to [0,1]; .62 is deliberately
    // conservative so the semantic path recovers genuine paraphrases without reintroducing false positives.
    public bool EnableCorpusSemanticAttachment{get;init;}
    public decimal CorpusBranchMinSemanticSimilarity{get;init;}=.62m;
    // V3.8 Bounded Consensus Fallback: enterprise evidence wins clear conflicts; external-only
    // support is discounted unless corroborated by enterprise evidence.
    public decimal EvidenceConsensusThreshold{get;init;}=.25m;
    public decimal ExternalOnlySupportDiscount{get;init;}=.70m;
    public int MaximumCandidates{get;init;}=10;
    public bool EnableQueryContract{get;init;}=true;
    // Bounded parallelism (DB-seeded; see migration 0147). 1 disables parallel execution.
    public int GroundingConcurrency{get;init;}=4;
    public int ExternalRetrievalConcurrency{get;init;}=3;
    // Bounded parallelism for the per-level hierarchy-decomposition LLM calls. Within a single depth
    // level the parent batches produced by BuildHierarchyParentBatches are independent, so their
    // ProposeNextLevelAsync calls can run concurrently under this gate while the surrounding levels stay
    // strictly sequential and the children are re-assembled in deterministic batch order. 1 disables
    // parallelism (original sequential behavior). DB-seeded; default 3 to respect provider rate limits.
    public int HierarchyProposalConcurrency{get;init;}=3;
    // V2.2 information-directed exploration (DB-seeded; see migration 0149). Fail-soft: any
    // estimator/entropy failure skips the information round and continues V2.1 narrowing.
    public bool EnableInformationValue{get;init;}=true;
    public decimal InformationValueTriggerEntropy{get;init;}=.45m;
    // V3.20 Legal authority proposal (DB-seeded; see migration 0187). When enabled, a single fail-soft
    // LLM call proposes candidate primary authorities for the legal question; those authorities are used
    // only as RETRIEVAL LEADS for interpretive branches that name no citation and that the concept map
    // does not resolve. Every proposed authority still passes the unchanged mandatory identity +
    // proposition-support admission gates, so an unverifiable authority never becomes evidence.
    public bool EnableLegalAuthorityProposal{get;init;}=true;
    // R4 Legal Decision Normalization Gate (DB-seeded; see migration 0322). When enabled AND the run is a
    // matter-backed legal EVALUATE run, the dynamic pipeline routes its proposed dispositions through the
    // shared Outcome-Dependency Normalization Gate (deterministic material identity + shared-dependency
    // registration) before candidate competition, so the eligible normalized candidates drive the ranking.
    // Fail-soft and strictly EVALUATE-gated: any failure or non-legal run degrades to the unchanged pipeline.
    public bool EnableLegalDecisionNormalizationGate{get;init;}=true;
    // V2.8 Clarification Gate thresholds (DB-seeded; see migration 0152). ALL conditions must hold
    // for POLOXI to ask instead of answer — a single low metric never triggers a question.
    public bool EnableClarificationGate{get;init;}=true;
    // V3.2.1: raised from .60 so low-stability rankings with stalled retrieval ask instead of committing.
    public decimal ClarificationConfidenceThreshold{get;init;}=.65m;
    public decimal ClarificationWinnerStabilityThreshold{get;init;}=.50m;
    public decimal ClarificationMarginThreshold{get;init;}=.10m;
    // V2.8.5 Clarification Calibration (DB-seeded; see migration 0153): clarification must converge.
    // The round cap stops endless questioning; the gain floor stops follow-up questions when the
    // previous answer measurably failed to reduce intent uncertainty.
    public int MaximumClarificationRounds{get;init;}=2;
    public decimal MinimumClarificationGain{get;init;}=.10m;
    public int MaximumInformationRounds{get;init;}=3;
    public int MaximumInformationTargetsPerRound{get;init;}=2;
    public decimal MinimumInformationValue{get;init;}=.55m;
    public decimal MinimumActualInformationGain{get;init;}=.05m;
    public int InformationNoProgressRounds{get;init;}=2;
    public decimal InformationValueLlmWeight{get;init;}=.60m;
    public decimal InformationValueEvidenceGapWeight{get;init;}=.15m;
    public decimal InformationValueBranchWeight{get;init;}=.15m;
    public decimal InformationValueCandidateNeedWeight{get;init;}=.10m;
    // Phase 1 (VNext): information-round criterion weights (DB-seeded; see migration 0164). Defaults
    // preserve the original hardcoded raw-score formula exactly.
    public decimal CriterionUncertaintyWeight{get;init;}=.20m;
    public decimal CriterionRankingImpactWeight{get;init;}=.25m;
    public decimal CriterionDiscriminationWeight{get;init;}=.25m;
    public decimal CriterionEvidenceAvailabilityWeight{get;init;}=.15m;
    public decimal CriterionNoveltyWeight{get;init;}=.10m;
    public decimal CriterionRedundancyPenalty{get;init;}=.05m;
    // Phase 2a Challenge-the-Winner (DB-seeded; see migration 0165). Default OFF: current behavior
    // is bit-identical until explicitly enabled. Watch mode only — outcome is audit data.
    public bool EnableChallengeRound{get;init;}=false;
    public decimal ChallengeMarginThreshold{get;init;}=.10m;
    // POLOXI ABV advisory stage (DB-seeded; see migration 0203). Default OFF: when disabled, the
    // Wide pipeline skips the ABV intent LLM call entirely and AbvAction stays null. ABV is
    // advisory/fail-soft, so the delivered answer is never affected either way.
    public bool EnableAbv{get;init;}=false;
    // Total wall-clock budget for the external grounding phase (DB-seeded; see migration 0204).
    // When elapsed, in-flight retrievals are cancelled fail-soft and the run proceeds with the
    // evidence already gathered. 0 disables the budget.
    public int ExternalGroundingBudgetSeconds{get;init;}=120;
    // Tiered model routing (DB-seeded; see migration 0205). When enabled, mechanical strict-JSON
    // stages (intent, hierarchy step, query contract, candidate enumeration, legal-authority
    // proposal, information value, challenge round, candidate matrix, ABV) always run on FastModelCode
    // regardless of the requested model, so selecting a reasoning model (e.g. Astra) only costs
    // reasoning latency on the user-facing synthesis calls. Their output is a bounded schema a fast
    // model produces reliably, and every value still faces the deterministic filters/evidence gates
    // downstream. When disabled, every stage routes through the requested model (legacy behavior).
    public bool EnableTieredModelRouting{get;init;}=true;
    // Fast-tier model code used by mechanical stages when EnableTieredModelRouting is on. Must be an
    // active CHAT deployment with feature routes for the wide mechanical features. Also the Auto default.
    public string FastModelCode{get;init;}="gpt-4.1-mini";
    // DB-backed model code for the Deep Citation search (Legal Answer composer) synthesis call. Under
    // Auto this is the model that renders the final senior-attorney Deep Citations prose. An explicit
    // model selection in the page's Model dropdown still overrides this. Must be an active CHAT
    // deployment with feature routes for the wide synthesis features (DB-seeded; see migration 0490).
    public string DeepCitationModelCode{get;init;}="gpt-5.5";
    // V3.11 Guardrail-Constrained Weighted Utility: ordinary preference scores remain compensatory,
    // but guardrail criteria apply a deterministic veto-inspired penalty when performance is below
    // an acceptable floor. The LLM may describe criteria; POLOXI owns these thresholds and math.
    public bool EnableGuardrailPenalty{get;init;}=true;
    public decimal GuardrailVetoThreshold{get;init;}=.20m;
    public decimal GuardrailAcceptableThreshold{get;init;}=.65m;
    public decimal GuardrailPenaltyExponent{get;init;}=.50m;
    // V3.12 Marginal-Value Hierarchy Stopping: continue expanding only while a new level is still
    // adding measurable value. Deterministic deltas over data POLOXI already computes — when BOTH
    // the evidence-coverage delta AND the aggregate-confidence delta of the latest level fall below
    // these floors (at depth ≥ MarginalValueMinimumDepth), expansion stops with MARGINAL_VALUE_STOP
    // instead of paying another expensive hierarchy LLM call for decorative branches.
    public bool EnableMarginalValueStopping{get;init;}=true;
    public int MarginalValueMinimumDepth{get;init;}=3;
    public decimal MarginalCoverageDeltaFloor{get;init;}=.05m;
    public decimal MarginalConfidenceDeltaFloor{get;init;}=.03m;
    // Deterministic values for LLM categorical judgments (VERY_LOW..VERY_HIGH).
    public decimal VeryLowInformationValue{get;init;}=.20m;
    public decimal LowInformationValue{get;init;}=.40m;
    public decimal MediumInformationValue{get;init;}=.60m;
    public decimal HighInformationValue{get;init;}=.80m;
    public decimal VeryHighInformationValue{get;init;}=1.00m;
    // V2.3 evidence-priority expansion guard and candidate admission (DB-seeded; see migration 0150).
    public int EvidencePriorityMinimumDepth{get;init;}=4;
    public decimal EvidencePriorityCoverageFloor{get;init;}=.35m;
    public int MinimumCandidateDimensionSupport{get;init;}=2;
    // V3.0 Evidence-Guided Adaptive Narrowing (DB-seeded; see migration 0155). Fail-soft: any
    // narrowing failure skips the evaluation and continues the V2.x pipeline unchanged.
    public bool EnableAdaptiveNarrowing{get;init;}=true;
    // Branch resolution eligibility: a branch may be RESOLVED only when its evidence support meets
    // the coverage floor AND its share of the round's investigation value is below the IV floor.
    public decimal NarrowingBranchCoverageFloor{get;init;}=.60m;
    public decimal NarrowingInformationValueFloor{get;init;}=.35m;
    // Reopen trigger: a RESOLVED branch reopens when its evidence support moves by at least this much.
    public decimal NarrowingReopenSupportDelta{get;init;}=.15m;
    // Candidate deferral eligibility: sufficient signal coverage AND at least this relative score gap
    // behind the leader. Candidates below the coverage floor go to WATCH (investigate, never eliminate).
    public decimal NarrowingCandidateCoverageFloor{get;init;}=.50m;
    public decimal NarrowingCandidateScoreGap{get;init;}=.40m;
    // Discovery admission gate: a newly discovered name is admitted only when attested by at least
    // this many distinct evidence hosts/mentions; per-round admission budget caps expansion cost.
    public int NarrowingDiscoveryMinimumSupport{get;init;}=2;
    public int MaximumCandidateAdmissionsPerRound{get;init;}=5;
    // V3.2 Answer-Kind-Aware Workflow Routing (DB-seeded; see migration 0157). The Stage 0
    // AnswerKind classification tunes (never forks) the pipeline: depth ceilings and information
    // round caps per kind. A depth ceiling of 0 means "use the full default"; unknown/null kinds
    // always run the full pipeline (fail-safe toward thoroughness, never toward speed).
    public bool EnableAnswerKindRouting{get;init;}=true;
    // V3.17 Deliverable Synthesis: when true (default), RESOLUTION answers and no-candidate fallbacks
    // receive a deterministic structured deliverable (determinacy verdict, blocking inputs, best-supported
    // reason, citations) instead of bare interpretive prose. Fail-soft: false restores the raw-prose fallback.
    public bool EnableDeliverableSynthesis{get;init;}=true;
    // DB-backed eligibility indicators for resolution-like grouped ambiguity branches. Empty means only
    // structural answer-kind metadata can trigger grouped deliverable synthesis.
    public IReadOnlyCollection<string> DeliverableSynthesisIndicators{get;init;}=[];
    public int ContentEnumerationDepthCeiling{get;init;}=2;
    public int ContentEnumerationMaxInformationRounds{get;init;}=1;
    public int SingleAnswerDepthCeiling{get;init;}=2;
    public int SingleAnswerMaxInformationRounds{get;init;}
    // V3.3 POLOXI.AnswerKind lookup table (DB-seeded; see migration 0159). When rows exist they are
    // the source of truth for answer-kind recognition, per-kind budgets, and whether the deterministic
    // Candidate Competition applies; the per-kind config keys above remain only as compiled fallbacks
    // when the table is empty. Fail-safe toward the full pipeline.
    public IReadOnlyCollection<WideAnswerKindDefinition>AnswerKinds{get;init;}=[];
    // V3.3: the ReweightCandidatesByClarificationAnswer boost factor (score * (1 + boost * overlap)),
    // moved from a compiled .35m constant to a DB-seeded dial.
    public decimal ClarificationReweightBoost{get;init;}=.35m;
    // V3.18 Resolution Deepening (R+1 Decisive Sub-Resolution): a bounded, RESOLUTION-only second
    // competition pass that fires ONLY after POLOXI has found the right ambiguity but the surviving
    // resolution proposition still bundles multiple legally distinct, outcome-determining mechanisms
    // (the "if X or Y or Z" shape). It decomposes the outcome-changing discriminators ("what would
    // have to be true for A vs B to win?") and scores them through the existing Candidate x Branch
    // path - it is NOT a new generic hierarchy level. Default OFF: current behavior is bit-identical
    // until a benchmark earns promotion. When ON, it runs for EVERY substantive RESOLUTION and
    // challenges the resolution, rather than waiting for the resolution to recognize its own weakness.
    public bool EnableResolutionDeepening{get;init;}=false;
    // Bounds on the decisive-condition decomposition: below the minimum there is nothing to deepen;
    // above the maximum the extra branches are capped to protect latency and avoid branch explosion.
    public int ResolutionDeepeningMinConditions{get;init;}=2;
    public int ResolutionDeepeningMaxConditions{get;init;}=4;
    // Option 5 adaptive Domain Pack coverage batches (DB-seeded; see migration 0433). Every in-scope L2
    // is assigned to a uniform budget-sized batch; returned coverage is validated in code and thin/missing
    // parents get one targeted retry. Tier A/B ordering and context-density were removed (0471 cleanup);
    // all parents are packed uniformly.
    public int L3BatchSize{get;init;}=8;
    public int L3BatchInputBudgetChars{get;init;}=30000;
    public int L3PassagesPerParent{get;init;}=4;
    public int L3MinimumPropositionsPerParent{get;init;}=2;
    public int L3MaxConcurrency{get;init;}=3;
    // Zero-evidence Evidence Type gate (reduces speculative L3 over-generation). When true, an EVD_ Evidence
    // Type parent that the matter supplies NO evidence for (no directly classified document, no mapped passage,
    // and no indexed passage) is held out of the L3 atomic-proposition pass and recorded as DEFERRED_ACQUISITION
    // instead of producing speculative "No X supplied" propositions that carry 0% evidence. Concepts (CPT_) are
    // never gated, required-coverage Evidence Types are never gated, and any EVD_ with evidence still runs L3.
    // Default true: the prior behaviour (every in-scope L2 reaches L3) is restored by setting this false.
    public bool GateZeroEvidenceEvidenceTypesFromL3{get;init;}=true;
    // Matter-funneled L3 (migration 0436). L3TierAThreshold is retained only to label the scope-ledger
    // audit TierCode; it no longer affects L3 batching or context density.
    public decimal L3TierAThreshold{get;init;}=0.35m;
    public int L3PassageMapConcurrency{get;init;}=4;
    public int L3PassageMapTopN{get;init;}=12;
    public int L3FactorSliceMaxItems{get;init;}=6;
    public bool EnableL2RelevanceReview{get;init;}=true;
    // Migration 0440: the review runs in dimension-grouped batches so the whole catalog is reviewed
    // (a single call truncated the catalog past the prompt budget).
    public int L2ReviewBatchSize{get;init;}=500;
    // Migration 0441: per-matter Evidence Type scope. When enabled, L3 generation reads
    // POLOXI.Legal_MatterEvidenceScope and only IN_SCOPE/PENDING_REVIEW targets receive atomic propositions.
    // Blended relevance below MatterScopeOutThreshold is auto-marked OUT_OF_SCOPE unless required-coverage,
    // document-present or PRIORITIZE-fired. USER decisions are never overwritten.
    public bool EnableMatterEvidenceScopeGate{get;init;}=true;
    public decimal MatterScopeOutThreshold{get;init;}=0.20m;
    // Migration 0443: inclusion-first scope. true = a target is IN_SCOPE only on a positive matter signal
    // (classified evidence item, PRIORITIZE rule, required coverage, mapped passage, matter-type match, or
    // blended relevance >= MatterScopeOutThreshold); false = legacy exclusion-first behaviour.
    public bool MatterScopeInclusionFirst{get;init;}=true;
    // Migration 0445: scope-gate integrity. L2 review batches are sized by serialized prompt characters (never
    // silently truncated), retried within bounds, and unscored targets end as REVIEW_FAILED - never admitted.
    // Passage admission needs MatterScopeMinimumMappedPassages distinct passages or one decisive passage.
    // DomainPackDepthCeiling bounds AUTOMATIC serial deepening in Domain Pack mode only (0 = no ceiling).
    public int DomainPackDepthCeiling{get;init;}=3;
    public int L2ReviewPromptBudgetChars{get;init;}=24000;
    public int L2ReviewMaxRetries{get;init;}=2;
    public int L2ReviewConcurrency{get;init;}=4;
    public int MatterScopeMinimumMappedPassages{get;init;}=2;
    public decimal MatterScopeDecisivePassageScore{get;init;}=0.60m;
    public decimal MatterScopePendingReviewFloor{get;init;}=0.10m;
    // Migration 0448: zero-score cleanup + evidence-aware L3 routing. LLM score <= ZeroScoreCeiling is OUT_OF_SCOPE
    // unless a concrete reopening trigger exists; IN_SCOPE Evidence Types with ABSENT evidence and LLM score below
    // ImmediateRelevance are DEFERRED to acquisition (no L3 call) when EnableEvidenceAwareL3Routing is true.
    public decimal MatterScopeZeroScoreCeiling{get;init;}=0.05m;
    public decimal MatterScopeImmediateRelevance{get;init;}=0.60m;
    public bool EnableEvidenceAwareL3Routing{get;init;}=true;
    // Migration 0462: Candidate Landscape composer sharding. Candidates per concurrent composer call
    // (same model/prompt/context/schema per slice, merged afterwards). 0 or >= candidate count = single call.
    public int LandscapeShardSize{get;init;}=6;
    // Migration 0494: Candidate Landscape full-narrative cap. When > 0, only the top-N ranked candidates
    // receive the expensive LLM-authored narrative; every remaining candidate keeps its deterministic
    // narrative (already built from persisted scores + interpretive results) via the existing merge. ALL
    // candidates stay fully scored and ranked by the POLOXI Candidate x Branch competition - this dial only
    // trims presentation output tokens / composer shards, never the ranking. 0 = all candidates get the
    // LLM narrative (byte-for-byte unchanged behavior).
    public int LandscapeFullNarrativeTopN{get;init;}
}

// V3.3 answer-kind definition row from POLOXI.AnswerKind. DepthCeiling 0 and MaxInformationRounds
// null both mean "use the full defaults"; budgets only ever shrink, never expand.
public sealed record WideAnswerKindDefinition(string AnswerKindCode,int DepthCeiling,int? MaxInformationRounds,bool RunsCandidateCompetition);

// Stage 2.5 external grounding configuration loaded from Core.ConfigurationSetting (DB is the source of truth).
// A blank ApiKey or Enabled=false disables live retrieval; the pipeline degrades to interpretive-only answers.
public sealed record WideExternalGroundingConfiguration(bool Enabled,string ProviderCode,string ApiKey,int MaximumQueriesPerExecution,int MaximumSnippetsPerQuery,int CacheHours,int TimeoutSeconds);

// Legal-context grounding configuration loaded from Core.ConfigurationSetting (DB is the source of truth).
// Selected when the request ContextCode is LEGAL: retrieval is served by CourtListener (case law) and
// GovInfo/eCFR (statutes/regulations). A disabled flag or blank key/token disables that individual source.
public sealed record WideLegalGroundingConfiguration(
    bool Enabled,
    int MaximumQueriesPerExecution,
    int MaximumSnippetsPerQuery,
    int CacheHours,
    int TimeoutSeconds,
    bool CourtListenerEnabled,
    string CourtListenerBaseUrl,
    string CourtListenerApiToken,
    bool GovInfoEnabled,
    string GovInfoBaseUrl,
    string GovInfoApiKey,
    string EcfrBaseUrl,
    bool CornellLiiEnabled,
    string CornellLiiBaseUrl,
    // Minimum spacing (milliseconds) enforced between the START of consecutive CourtListener requests,
    // process-wide, so concurrent branch grounding cannot burst the strict anonymous rate limit and trip
    // HTTP 429 (DB-seeded; key Intelligence.SearchWide.LegalGrounding.CourtListener.MinRequestSpacingMs).
    // Default 1200ms. Throttles only CourtListener traffic; it does not affect GroundingConcurrency or
    // any other provider.
    int CourtListenerMinRequestSpacingMs = 1200);

public sealed record LegalAuthoritySourceDescriptor(
    Guid LegalAuthoritySourceId,
    string ProviderCode,
    string JurisdictionCode,
    string AuthorityKindCode,
    string CitationPattern,
    string BaseUrl,
    string DocumentUrlTemplate,
    string? SectionAnchorTemplate,
    string ExtractionStrategyCode,
    int Priority,
    string? MatterTypeCode = null,
    string? ApiEndpoint = null,
    string? ApiAccountId = null,
    string? ApiKey = null);

public sealed record LegalAuthorityDiscoveryRequest(
    Guid TenantId,
    string Query,
    string JurisdictionCode,
    string AuthorityKindCode,
    string CitationText);

public sealed record LegalAuthoritySourceRegistration(
    string ProviderCode,
    string JurisdictionCode,
    string AuthorityKindCode,
    string CitationPattern,
    string BaseUrl,
    string DocumentUrlTemplate,
    string? SectionAnchorTemplate,
    string ExtractionStrategyCode,
    int Priority,
    string DiscoveryMethodCode,
    string DiscoveryEvidenceUrl,
    DateTime VerifiedDateUtc,
    string? MatterTypeCode = null);

// ── Administration CRUD surface for the Legal Authority Source registry ──
// Full row projection for the admin management grid (includes enablement + audit).
public sealed record LegalAuthoritySourceAdminDto(
    Guid LegalAuthoritySourceId,
    string ProviderCode,
    string JurisdictionCode,
    string AuthorityKindCode,
    string? MatterTypeCode,
    string CitationPattern,
    string BaseUrl,
    string DocumentUrlTemplate,
    string? SectionAnchorTemplate,
    string ExtractionStrategyCode,
    string? DiscoveryMethodCode,
    string? DiscoveryEvidenceUrl,
    DateTime? VerifiedDateUtc,
    int Priority,
    bool IsEnabled,
    Guid? TenantId,
    DateTime CreatedDateUtc,
    DateTime? ModifiedDateUtc,
    string? ApiEndpoint = null,
    string? ApiAccountId = null,
    bool HasApiKey = false,
    DateTime? LastRunDateUtc = null,
    string? LastRunStatus = null);

// Create/update payload. LegalAuthoritySourceId == null/empty => create.
public sealed record SaveLegalAuthoritySourceRequest(
    string ProviderCode,
    string JurisdictionCode,
    string AuthorityKindCode,
    string? MatterTypeCode,
    string CitationPattern,
    string BaseUrl,
    string DocumentUrlTemplate,
    string? SectionAnchorTemplate,
    string ExtractionStrategyCode,
    string? DiscoveryMethodCode,
    string? DiscoveryEvidenceUrl,
    DateTime? VerifiedDateUtc,
    int Priority,
    bool IsEnabled,
    string? ApiEndpoint = null,
    string? ApiAccountId = null,
    string? ApiKey = null);

// Enable/disable toggle payload.
public sealed record ToggleLegalAuthoritySourceRequest(bool IsEnabled);

// DB-backed concept -> legal authority mapping (POLOXI.Legal_LegalConceptAuthority). Concept-only legal
// branches (e.g. "cure of delay", "implied waiver") produce no explicit citation, so this map resolves
// the decisive doctrine to a concrete UCC/U.S. Code citation that the citation-driven retrievers can
// fetch and the mandatory identity gate can verify. ConceptKeywords is a space-delimited AND-match;
// VerificationTokens is a comma-delimited list of distinctive tokens a retrieved source must contain.
public sealed record WideLegalConceptAuthorityDto(
    string ConceptKeywords,
    string CitationText,
    string AuthorityKindCode,
    string VerificationTokens,
    string? SourceLabel,
    string? DisplayName,
    // Comma-delimited domain-context tokens. When non-empty, at least one anchor must ALSO appear in the
    // text before this concept resolves, so domain-specific doctrines (e.g. UCC sale-of-goods statutes)
    // cannot fire on unrelated questions. Empty preserves the original keyword-only behavior.
    string ContextAnchors = "");

// A fresh real-world snippet retrieved at answer time.
// NOTE: This is a non-positional record with BOTH a parameterless constructor AND a 6-argument
// convenience constructor. Dapper requires a parameterless constructor to materialize rows via property
// setters; a positional record exposes only its primary constructor, so Dapper could not populate the
// extra settable columns (BranchId, AuthorityKind, etc.) and threw 'a parameterless default constructor
// ... is required'. The 6-arg constructor preserves the existing positional call sites in the legal
// source adapters, and all core properties are settable so Dapper can hydrate every column.
public sealed record WideExternalKnowledgeSnippet
{
    public WideExternalKnowledgeSnippet(){}

    public WideExternalKnowledgeSnippet(string query,string title,string url,string snippet,decimal score,DateTime retrievedDateUtc)
    {
        Query=query;
        Title=title;
        Url=url;
        Snippet=snippet;
        Score=score;
        RetrievedDateUtc=retrievedDateUtc;
    }

    public string Query{get;set;}=string.Empty;
    public string Title{get;set;}=string.Empty;
    public string Url{get;set;}=string.Empty;
    public string Snippet{get;set;}=string.Empty;
    public decimal Score{get;set;}
    public DateTime RetrievedDateUtc{get;set;}

    // Explicit, stable branch attribution: which branch this snippet was retrieved for. Preferred over
    // the legacy query-substring match (snippet.Query.Contains(branch.DisplayName)) because branch names
    // can change, overlap, or accidentally match unrelated query text. Null for general-web snippets and
    // legacy cache rows, which fall back to the query-based attribution.
    public Guid? BranchId{get;set;}
    public string? BranchDisplayName{get;set;}

    // Legal evidence-verification signals (deterministic, no LLM). Null/default for general-web snippets
    // and legacy rows so non-legal scoring is unchanged.
    // AuthorityKind: which legal source class the snippet was verified against (Case/Statute/Regulation).
    public string? AuthorityKind{get;set;}
    public string? SourceProvider{get;set;}
    public string? SourceVersion{get;set;}
    public string? Jurisdiction{get;set;}
    public bool ProviderIdentityVerified{get;set;}
    // AuthorityIdentityVerified: mandatory gate — did a retrieved source actually reference the proposed
    // authority? Proposition scoring can never rescue a snippet that failed this gate.
    public bool AuthorityIdentityVerified{get;set;}
    // PropositionSupportScore (0..1): deterministic overlap between the branch claim and the snippet text.
    // A weighting signal for evidence contribution, NOT a declaration of legal truth.
    public decimal PropositionSupportScore{get;set;}
    // PropositionSupportStatus: VERIFIED_SUPPORT | AUTHORITY_FOUND_BUT_SUPPORT_UNCLEAR | UNVERIFIED.
    public string? PropositionSupportStatus{get;set;}

    // Authoritative source-document version for matter-corpus snippets (MATTER_CORPUS provider). When set,
    // the UI can open/stream the ACTUAL uploaded document via the authenticated content endpoint instead of
    // the non-navigable matter-corpus:// identity Url. Null for general-web/live snippets and legacy rows.
    public Guid? LegalDocumentVersionId{get;set;}
    // Human-readable source file name for the corpus document, used as the link/preview title. Null when
    // no backing document version is resolved.
    public string? LegalDocumentFileName{get;set;}
}

// LLM structured outputs (strict JSON schema payloads).
public sealed record WideProposedBranch(string BranchCode,string DisplayName,string Interpretation,string? CapabilityCode,string? SearchText,decimal Confidence,bool ContinueNarrowing,string? StopReason,string? ParentBranchCode)
{
    // V2.3: ALTERNATIVE or DIMENSION; anything else defaults to ALTERNATIVE for backward compatibility.
    public string? SemanticType{get;init;}
    // V3.12: HARD_CONSTRAINT | GUARDRAIL | PREFERENCE | CONTEXT; anything else defaults to
    // PREFERENCE so pre-role behavior (keyword fallbacks) is preserved.
    public string? BranchRole{get;init;}
    // Option 5: stable passage anchors the model cites for this proposition (ids come from the prompt's
    // passage index). Unknown ids are dropped in code; fabricated anchors never persist.
    public IReadOnlyCollection<WideProposedAnchor> Anchors{get;init;}=[];
    // Matter-funneled L3 (0436): explicit graph edges. Codes must be present in the same response or the
    // assigned parent list; unknown codes are dropped in code and never persisted.
    public IReadOnlyCollection<string> DependsOn{get;init;}=[];
    public IReadOnlyCollection<string> EquivalentTo{get;init;}=[];
}

// Option 5 passage anchor emitted by the model.
public sealed record WideProposedAnchor(string PassageId,string? Quote,string? Role);

// Option 5: per-assigned-parent coverage statement the model must return for EVERY parent in the batch.
// Status: PROPOSITIONS_GENERATED | INFORMATION_GAP | NOT_APPLICABLE. A parent missing from this list is
// treated as uncovered and recovered by a targeted call.
public sealed record WideParentCoverage(string ParentBranchCode,string Status,string? Reason);

public sealed record WideIntentProposal(string ConceptCode,string DisplayName,decimal AmbiguityScore,IReadOnlyCollection<WideProposedBranch> Branches);

public sealed record WideLevelProposal(IReadOnlyCollection<WideProposedBranch> Branches)
{
    // Option 5 coverage envelope; empty for legacy single-parent/non-batch calls.
    public IReadOnlyCollection<WideParentCoverage> ParentCoverage{get;init;}=[];
}

// Option 6 optional priority review output: ordinal usefulness per L2 parent (NOT outcome support).
public sealed record WideL2PriorityProposal(IReadOnlyCollection<WideL2PriorityItem> Items);
public sealed record WideL2PriorityItem(string BranchCode,int Rank,string? Reason);

// ── Option 5 ledgers (migration 0433) ──
public static class WideScopeStatuses{public const string InScope="IN_SCOPE";public const string ExcludedByRule="EXCLUDED_BY_RULE";public const string ExcludedDeterministic="EXCLUDED_DETERMINISTIC";}
public static class WideProcessingResults
{
    public const string PropositionsGenerated="PROPOSITIONS_GENERATED";
    public const string InformationGap="INFORMATION_GAP";
    public const string NotApplicable="NOT_APPLICABLE";
    public const string ThinResult="THIN_RESULT";
    public const string UnprocessedCallCeiling="UNPROCESSED_CALL_CEILING";
    public const string Failed="FAILED";
    // 0448: IN_SCOPE Evidence Type with ABSENT evidence and relevance below MatterScopeImmediateRelevance.
    // Routed to acquisition; no L3 model call this run; not counted as unprocessed coverage.
    public const string DeferredAcquisition="DEFERRED_ACQUISITION";
}

// One row per configured L2 target (Concept or EvidenceType) per run. WideBranchId is null only for
// rule-excluded targets that were never materialized.
public sealed record WideBranchScopeRecord(Guid WideBranchScopeId,Guid WideExecutionId,Guid? WideBranchId,Guid TenantId,string TargetKindCode,string TargetCode,string DimensionCode,string DisplayName,string ScopeStatusCode,string DecidedByCode,string? Reason,bool IsPrioritized,bool IsRequiredCoverage,bool DocumentPresent,int MappedPassageCount,decimal? PriorityScore,string? TierCode,int SortOrder)
{
    // 0436: deterministic, auditable matter-relevance reasons behind PriorityScore/TierCode.
    public string? RelevanceReasons{get;init;}
}

// 0436: persisted per-execution top-N passage mapping for one L2 parent (computed once by bounded workers).
public sealed record WideBranchPassageMapRecord(Guid WideBranchPassageMapId,Guid WideExecutionId,Guid WideBranchId,Guid LegalDocumentPassageId,Guid TenantId,string MatchMethodCode,decimal Score,int RankOrder);

// One row per in-scope L2 per generation attempt.
public sealed record WideBranchProcessingRecord(Guid WideBranchProcessingId,Guid WideExecutionId,Guid WideBranchId,Guid TenantId,int LevelNumber,int BatchNumber,int AttemptNumber,string ProcessingResultCode,int PropositionCount,string? Reason)
{
    // Per-call telemetry (0449). One provider call is shared by every parent in the batch; group by
    // ProviderRequestId to count distinct calls. Null when no model call happened (deferred / ceiling / throttled).
    public int? ParentsInBatch{get;init;}
    public string? BatchTierCode{get;init;}
    public int? DurationMs{get;init;}
    public int? InputTokenCount{get;init;}
    public int? OutputTokenCount{get;init;}
    public string? ModelCode{get;init;}
    public string? ProviderCode{get;init;}
    public string? ProviderRequestId{get;init;}
}

// Shared-proposition reconciliation: the canonical child is kept once; every other parent that
// produced the same proposition is linked here so scoring counts the proposition once per parent path.
public sealed record WidePropositionLinkRecord(Guid WidePropositionLinkId,Guid WideExecutionId,Guid CanonicalWideBranchId,Guid LinkedParentWideBranchId,Guid TenantId,string LinkKindCode,string MatchMethodCode,decimal Confidence,string? SupersededBranchCode);

// Proposition -> extracted passage anchor (evidence extracted once, referenced by stable id).
public sealed record WidePropositionAnchorRecord(Guid WidePropositionAnchorId,Guid WideExecutionId,Guid WideBranchId,Guid LegalDocumentPassageId,Guid TenantId,int? PageNumber,string? Quote,string AnchorRoleCode,string? PassageContentHash);

public sealed record WideAnswerProposal(string Answer,string VerificationCode,decimal Confidence,IReadOnlyCollection<WideAnswerAction> SuggestedActions,IReadOnlyCollection<int> RelevantEvidenceNumbers)
{
    public IReadOnlyCollection<WideExternalReference> ExternalReferences{get;init;}=[];
    public IReadOnlyCollection<WideInterpretiveResult> InterpretiveResults{get;init;}=[];
    // V2.9.1: evidence-grounded per-candidate insight themes (best-for phrase, praise themes,
    // complaint themes). The LLM may only echo themes present in the supplied evidence/snippets.
    public IReadOnlyCollection<WideCandidateInsight> CandidateInsights{get;init;}=[];
}

// V2.9.1: one candidate's grounded human-facing insight themes.
public sealed record WideCandidateInsight(string CandidateName,string? BestFor,IReadOnlyCollection<string> PraisedFor,IReadOnlyCollection<string> WatchOutFor);

public sealed record WideExternalReference(string Title,string Url,string Source,string Summary,string BranchDisplayName);

public sealed record WideInterpretiveResult(string BranchDisplayName,string Interpretation,IReadOnlyCollection<WideInterpretiveResultItem> Items)
{
    public string DataVolatility{get;init;}="STABLE";
}

public sealed record WideInterpretiveResultItem(int RankNumber,string Name,string Detail,decimal? Score=null)
{
    // Open-ended facets the LLM may attach to an item (date, location, etc.). Defaulted empty so the
    // existing answer schema stays backward compatible; populated by ENRICH follow-up transforms.
    public IReadOnlyCollection<WideResultItemAttribute> Attributes{get;init;}=[];
}

public sealed record WideResultItemAttribute(string Label,string Value);

// LLM proposal shape for the follow-up intent classifier (deserialized from the classifier schema).
public sealed record WideFollowUpClassifierProposal(string Intent,decimal Confidence,IReadOnlyCollection<string> RequestedFacets,string Reason);

// Single-call conversation-turn follow-up proposal: the LLM returns the classified intent PLUS the
// fully-bound answer/result for the follow-up (headline, winner, answer, and the interpretive result
// set) so the rendered turn always matches the prompt that produced it.
public sealed record WideFollowUpTurnProposal(
    string Intent,
    decimal Confidence,
    string? EffectiveQuery,
    string? Headline,
    string? WinnerDisplayName,
    string? Answer,
    IReadOnlyCollection<WideInterpretiveResult> InterpretiveResults);

public sealed record WideAnswerAction(string DisplayName,string NavigationRoute,string Rationale);

// V2.1 LLM structured outputs.
public sealed record WideQueryContractProposal(string? EntityType,string? GeographicConstraint,int? RequestedCount,string? RankingConcept,IReadOnlyCollection<string> HardConstraints,IReadOnlyCollection<string> AmbiguousConcepts,IReadOnlyCollection<string> OutputRequirements)
{
    public string? AnswerKind{get;init;}
    public string? CandidateKind{get;init;}
    public string? Intent{get;init;}
    public string? TargetObject{get;init;}
    public IReadOnlyCollection<string> RequiredTerms{get;init;}=[];
    public IReadOnlyCollection<string> ExcludedTerms{get;init;}=[];
    public IReadOnlyCollection<string> AmbiguousTerms{get;init;}=[];
    public string? SafetyRiskCode{get;init;}
    public string? OutputShape{get;init;}
    public bool RequiresClarification{get;init;}
    public string? ClarificationQuestion{get;init;}
    public string? ClarificationTarget{get;init;}
    public IReadOnlyCollection<string> ClarificationOptions{get;init;}=[];
    public bool IsSafetySensitive{get;init;}
}

public sealed record WideCandidateScoringProposal(IReadOnlyCollection<WideCandidateScore> Candidates);

public sealed record WideCandidateScore(string Name,string? Detail,bool ViolatesConstraint,string? ConstraintViolationReason,IReadOnlyCollection<WideCandidateBranchEvidence> BranchScores)
{
    // V3.10 SB - Structural Boolean riding the existing scoring call: is this a concrete entity of
    // the kind the query asks for (a specific city/company/product), not a criterion, category, or
    // description? Untrusted LLM signal - it demotes admission tier but never hard-excludes alone.
    // Defaults true so older/partial responses keep pre-V3.10 behavior.
    public bool IsEntityOfRequestedKind{get;init;}=true;
}

public sealed record WideCandidateBranchEvidence(string BranchDisplayName,decimal EvidenceScore);

// Raw Candidate x Branch matrix response shape. Mirrors WideCandidateScore, but EvidenceScore is nullable:
// null is the schema's permitted missing-value convention meaning "the supplied analysis, propositions,
// evidence, contradictions, and unresolved conditions are insufficient to assess this cell". A null cell is
// never converted into a numeric score downstream; it is withheld from the composite and recorded as
// insufficient so no recovery re-ask, interpretive gap fill, or baseline prior can invent support for it.
public sealed record WideCandidateAssessmentProposal(IReadOnlyCollection<WideCandidateAssessment> Candidates);

public sealed record WideCandidateAssessment(string Name,string? Detail,bool ViolatesConstraint,string? ConstraintViolationReason,IReadOnlyCollection<WideCandidateBranchAssessment>? BranchScores)
{
    public bool IsEntityOfRequestedKind{get;init;}=true;
}

public sealed record WideCandidateBranchAssessment(string BranchDisplayName,decimal? EvidenceScore);

// Persistence records.
public sealed record WideExecutionStart(Guid TenantId,Guid UserId,string QueryText,string CorrelationId)
{
    // V3.4: links a clarification continuation to the execution that asked the question.
    public Guid? ParentWideExecutionId{get;init;}
    // Links this Wide execution to the originating matter so the Candidate Full Analysis
    // drill-down can rehydrate the same persisted candidates/branches by matter. Null for
    // ad-hoc (non-matter) wide searches.
    public Guid? MatterId{get;init;}
}

public sealed record WideBranchRecord(Guid WideBranchId,Guid WideExecutionId,Guid? ParentWideBranchId,Guid TenantId,int LevelNumber,string BranchCode,string DisplayName,string Interpretation,string? CapabilityCode,string? SearchText,string GroundingStatusCode,int EvidenceCount,decimal Confidence,bool ContinueNarrowing,string? StopReason,bool IsEliminated,string? EliminationReason,int SortOrder)
{
    public string BranchStateCode{get;init;}=WideBranchStates.Active;
    public string SemanticTypeCode{get;init;}=WideBranchSemanticTypes.Alternative;
    // V3.12 explicit semantic role assigned at proposal time; PREFERENCE is the safe default that
    // preserves pre-role behavior (ordinary compensatory scoring + keyword fallbacks).
    public string BranchRoleCode{get;init;}=WideBranchRoles.Preference;
    public decimal InterpretationPrior{get;init;}
    public decimal EvidenceSupport{get;init;}
    public decimal PoloxiConfidence{get;init;}
}

public sealed record WideCandidateRecord(Guid WideCandidateId,Guid WideExecutionId,Guid TenantId,string DisplayName,string? Detail,decimal CompositeScore,int RankNumber,bool IsConstraintViolation,string? ConstraintViolationReason,IReadOnlyCollection<WideCandidateBranchScoreRecord> BranchScores)
{
    // Advisory, optional per-outcome estimates. Currently always null (no model population); the schema,
    // persistence, and UI are wired so a future pipeline stage can fill them without further plumbing.
    public string? EstimatedResolutionLabel{get;init;}
    public string? EstimatedCostBand{get;init;}
}

public sealed record WideCandidateBranchScoreRecord(Guid WideCandidateBranchScoreId,Guid WideCandidateId,Guid WideBranchId,Guid TenantId,string BranchDisplayName,decimal EvidenceScore);

// ── Matter-addressable read model ───────────────────────────────────────────
// Read-only projections used to rehydrate the latest completed Wide execution for
// a matter so the Candidate Full Analysis drill-down shows the SAME candidates the
// Overview rendered. These are flat read rows mapped from the persisted Wide store.
public sealed record WideExecutionSummary(Guid WideExecutionId,Guid TenantId,Guid? MatterId,string QueryText,string StatusCode,string? TerminationReasonCode,int DepthReached,int LlmCallCount,decimal FinalConfidence,string? FinalAnswer,long DurationMilliseconds,DateTime CreatedDateUtc);

public sealed record WideCandidateReadRow(Guid WideCandidateId,Guid WideExecutionId,string DisplayName,string? Detail,decimal CompositeScore,int RankNumber,bool IsConstraintViolation,string? ConstraintViolationReason);

public sealed record WideBranchReadRow(Guid WideBranchId,Guid? ParentWideBranchId,int LevelNumber,string BranchCode,string DisplayName,string? Interpretation,string BranchStateCode,decimal Confidence,decimal InterpretationPrior,decimal EvidenceSupport,decimal PoloxiConfidence,int EvidenceCount,bool IsEliminated,int SortOrder);

// Batch persistence rows (one round trip per level/phase instead of per branch).
public sealed record WideBranchOutcomeUpdate(Guid WideBranchId,string GroundingStatusCode,int EvidenceCount,bool IsEliminated,string? EliminationReason);

public sealed record WideBranchScoreUpdate(Guid WideBranchId,string BranchStateCode,decimal InterpretationPrior,decimal EvidenceSupport,decimal PoloxiConfidence);

// ── V2.2 Information-Directed Exploration ──────────────────────────────────────
// Terminology is deliberate: EstimatedInformationValue is the LLM-assisted PREDICTION of how
// valuable an investigation is likely to be; ActualInformationGain is the mathematically MEASURED
// entropy reduction after evidence arrives. They are never interchangeable.

// Allowed categorical judgment values returned by the batched Information Value estimator.
public static class WideInformationCategories
{
    public const string VeryLow="VERY_LOW";
    public const string Low="LOW";
    public const string Medium="MEDIUM";
    public const string High="HIGH";
    public const string VeryHigh="VERY_HIGH";
    public static readonly IReadOnlyCollection<string> All=[VeryLow,Low,Medium,High,VeryHigh];
}

// Deterministic Shannon entropy over the eligible (ACTIVE/SECONDARY) branch belief distribution.
public sealed record WideEntropyResult(decimal Entropy,decimal MaximumEntropy,decimal NormalizedEntropy,int EligibleBranchCount)
{
    // V2.3: which distribution this uncertainty was measured over (BRANCH or CANDIDATE).
    public string EntropyBasisCode{get;init;}=WideEntropyBases.Branch;
}

// Response DTO: one information round with its measured before/after uncertainty and targets.
public sealed record WideInformationRoundDto(int RoundNumber,decimal EntropyBefore,decimal NormalizedEntropyBefore,decimal? EntropyAfter,decimal? NormalizedEntropyAfter,decimal? ActualInformationGain,decimal? RawEntropyDelta,IReadOnlyCollection<WideInformationTargetDto> Targets)
{
    // V2.3: which distribution this round's uncertainty was measured over (BRANCH or CANDIDATE).
    public string EntropyBasisCode{get;init;}=WideEntropyBases.Branch;
    // V2.5 entropy audit: max entropy (log2 N, bits) and measured population size before/after,
    // so a "0 bits" round is distinguishable from rounding or a population change.
    public decimal? MaxEntropyBefore{get;init;}
    public decimal? MaxEntropyAfter{get;init;}
    public int? PopulationCountBefore{get;init;}
    public int? PopulationCountAfter{get;init;}
}

public sealed record WideInformationTargetDto(string BranchDisplayName,string UncertaintyCode,string RankingImpactCode,string CandidateDiscriminationCode,string EvidenceAvailabilityCode,string NoveltyCode,string RedundancyCode,decimal RawEstimatedInformationValue,decimal AdjustedInformationValue,bool WasSelected,int? SelectionRank,string? EvidenceTarget,string? Rationale);

// LLM structured output for the single batched Information Value estimation call.
public sealed record WideInformationValueProposal(IReadOnlyCollection<WideInformationTargetProposal> Targets);

public sealed record WideInformationTargetProposal(string BranchCode,string Uncertainty,string RankingImpact,string CandidateDiscrimination,string EvidenceAvailability,string Novelty,string Redundancy,string? EvidenceTarget,string Rationale)
{
    // Falsifiable predictions: which current candidates should move, and in what direction/magnitude,
    // if this branch is investigated. POLOXI later scores direction/magnitude accuracy against reality.
    public IReadOnlyCollection<WideRankingChangePrediction> PredictedRankingChanges{get;init;}=[];
}

public sealed record WideRankingChangePrediction(string Candidate,string Direction,string Magnitude);

// Persistence records (POLOXI.WideInformationRound / Target / Prediction; see migration 0149).
public sealed record WideInformationRoundRecord(Guid WideInformationRoundId,Guid WideExecutionId,Guid TenantId,int RoundNumber,decimal EntropyBefore,decimal NormalizedEntropyBefore,DateTime StartedDateUtc)
{
    public string EntropyBasisCode{get;init;}=WideEntropyBases.Branch;
    public decimal? EntropyAfter{get;init;}
    public decimal? NormalizedEntropyAfter{get;init;}
    public decimal? ActualInformationGain{get;init;}
    public decimal? RawEntropyDelta{get;init;}
    public int SelectedTargetCount{get;init;}
    public DateTime? CompletedDateUtc{get;init;}
    // V2.5 entropy audit: max entropy (log2 N, bits) and measured population size before/after.
    public decimal? MaxEntropyBefore{get;init;}
    public decimal? MaxEntropyAfter{get;init;}
    public int? PopulationCountBefore{get;init;}
    public int? PopulationCountAfter{get;init;}
}

public sealed record WideInformationTargetRecord(Guid WideInformationTargetId,Guid WideInformationRoundId,Guid WideBranchId,Guid TenantId,string UncertaintyCode,string RankingImpactCode,string CandidateDiscriminationCode,string EvidenceAvailabilityCode,string NoveltyCode,string RedundancyCode,decimal RawEstimatedInformationValue,decimal AdjustedInformationValue,bool WasSelected,int? SelectionRank,string? EvidenceTarget,string? Rationale)
{
    public decimal? CalibrationFactor{get;init;}
    public decimal? ExpectedRetrievalCost{get;init;}
    public decimal? InformationValuePerCost{get;init;}
    public int PredictedRankingImpactCount{get;init;}
    public int PredictedUpCount{get;init;}
    public int PredictedDownCount{get;init;}
    public decimal? DirectionAccuracy{get;init;}
    public decimal? MagnitudeAccuracy{get;init;}
}

public sealed record WideInformationPredictionRecord(Guid WideInformationPredictionId,Guid WideInformationTargetId,Guid TenantId,string CandidateName,string PredictedDirection,string PredictedMagnitude)
{
    public decimal? ScoreBefore{get;init;}
    public int? RankBefore{get;init;}
    public decimal? ScoreAfter{get;init;}
    public int? RankAfter{get;init;}
    public string? ActualDirection{get;init;}
    public string? ActualMagnitude{get;init;}
    public bool? DirectionCorrect{get;init;}
    public bool? MagnitudeCorrect{get;init;}
}

// V3.0 persistence record (POLOXI.WideNarrowingIteration; see migration 0155). Transitions are
// stored as JSON — every narrowing decision keeps its provenance (subject, states, reason).
public sealed record WideNarrowingIterationRecord(Guid WideNarrowingIterationId,Guid WideExecutionId,Guid TenantId,int RoundNumber,string TrendCode,int ActiveBranchCountBefore,int ActiveBranchCountAfter,int CandidateCountBefore,int CandidateCountAfter,decimal NormalizedEntropyBefore,decimal? NormalizedEntropyAfter,decimal? ActualInformationGain,int ResolvedBranchCount,int ReopenedBranchCount,int AdmittedCandidateCount,int DiscoveredNotAdmittedCount,string TransitionsJson);

// Execution-level entropy summary persisted at completion (POLOXI.WideExecution V2.2 columns).
public sealed record WideExecutionEntropyUpdate(Guid WideExecutionId,decimal? InitialEntropy,decimal? FinalEntropy,decimal? InitialNormalizedEntropy,decimal? FinalNormalizedEntropy,decimal? TotalActualInformationGain,int InformationRoundCount,int InformationTargetCount,int InformationRetrievalCount)
{
    public string? EntropyBasisCode{get;init;}
    // V2.8 clarification state (POLOXI.WideExecution columns; see migration 0152). Persisted so a
    // follow-up user answer continues the same reasoning context instead of restarting blind.
    public decimal? DecisionConfidence{get;init;}
    public string? ClarificationTarget{get;init;}
    public string? ClarificationQuestion{get;init;}
    // V2.8.5 Clarification Calibration (POLOXI.WideExecution columns; see migration 0153). Persisted
    // per execution so calibration queries can measure which clarification targets actually work.
    public decimal? IntentEntropy{get;init;}
    public decimal? PriorIntentEntropy{get;init;}
    public decimal? ClarificationGain{get;init;}
    public int ClarificationRound{get;init;}
}
