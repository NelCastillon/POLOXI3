using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Legal.Application.Abstractions.Intelligence;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Abstractions.Services;
using Legal.Application.Features.Intelligence;
using Legal.Application.Features.Intelligence.Decision;
using Microsoft.Extensions.Logging;

namespace Legal.Application;

// Isolated clone of the POLOXI search orchestration used by /intelligence/search/poloxi_wide.
// Intentionally duplicates IntelligenceService.SearchWithPoloxiAsync so this "Wide" path can be
// tweaked freely without changing /intelligence/search/poloxi behavior.
public sealed partial class IntelligenceWide2Service(IIntelligenceRepository repository,IIntelligenceWide2Repository wideRepository,IAiProviderRouter aiProviderRouter,IExternalKnowledgeProvider externalKnowledgeProvider,ILegalRetriever legalRetriever,IPromptCatalog promptCatalog,IAdaptiveRetriever adaptiveRetriever,IAbvResolutionEngine abvEngine,ILegalDecisionRepository legalDecisionRepository,IErrorLogService errorLog,ILegalDocumentCorpusRepository documentCorpusRepository,ILogger<IntelligenceWide2Service> logger,IWide2ProgressPublisher? progressPublisher=null,ILegalHierarchyExecutionRepository? hierarchyExecutionRepository=null,Features.Intelligence.Decision.Channels.IChannelContributionProjectionService? channelProjectionService=null,ILegalDecisionContractRepository? decisionContractRepository=null,Features.Intelligence.Decision.Channels.IDecisionChannelOrchestrator? channelOrchestrator=null,Abstractions.Intelligence.ILegalAuthorityOrchestrationService? legalAuthorityOrchestration=null,Abstractions.Intelligence.IDecisionRevisionResolver? decisionRevisionResolver=null,Abstractions.Persistence.IChannelContributionRepository? channelContributionRepository=null,IRealPropertyRepository? realPropertyRepository=null):IIntelligenceWide2Service
{
    // Real-time cockpit KPI feed. Optional so hosts without SignalR (or tests) run unchanged. Publishing
    // is fully fail-soft: a broken/absent transport must never affect grounding, scoring, or readiness.
    private readonly IWide2ProgressPublisher _progressPublisher=progressPublisher??NullWide2ProgressPublisher.Instance;
    private string _progressCorrelationId=string.Empty;
    private int _progressCompetingOutcomes;
    private int _progressIdentifiedFactors;
    private int _progressAdmittedEvidence;

    // Distinct admitted-evidence count by entity identity ({EntityTypeCode}:{EntityId}). The running
    // evidence list accumulates one entry per branch/level a passage grounds under, so a raw .Count sums
    // occurrences and over-reports the cockpit "Admitted evidence" chip. Counting distinct identities keeps
    // the live value aligned with the final EnterpriseEvidenceCount reconciliation.
    private static int DistinctAdmittedEvidenceCount(IEnumerable<PoloxiEvidenceDto> evidence)=>
        evidence.Select(item=>$"{item.EntityTypeCode}:{item.EntityId:D}").Distinct(StringComparer.OrdinalIgnoreCase).Count();
    // Evidence types that survived every deterministic gate and were materialized as L2 branches for
    // L3 generation. Summed across dimensions by BuildDomainPackLevel2Branches.
    private int _progressEligibleEvidenceTypes;
    // Evidence types that also survived the matter funnel / Blended Score gate and were dispatched to L3.
    private int _progressL3EvidenceTypes;
    // ── Phase wall-clock telemetry ──
    // Captures the wall-clock duration of each coarse pipeline phase (ANALYZING, HIERARCHY, NARROWING, …)
    // using the existing progress markers as boundaries. This is the ONLY source of non-LLM phase timing:
    // AI.Legal_Execution meters LLM calls, but the retrieval/ranking/ARL work between stages was previously
    // invisible. The collected WideStageTimingDto entries are assigned to WideSearchResponse.StageTimings and
    // persisted by AnalysisRunLedgerWriter. Fully fail-soft and host-agnostic; never affects the answer.
    private readonly List<WideStageTimingDto> _phaseTimings=[];
    private readonly Stopwatch _phaseStopwatch=new();
    private string? _phaseCurrentCode;
    private long _phaseLastElapsedMs;
    // Resets the phase-timing collector at the start of a run.
    private void ResetPhaseTimings()
    {
        _phaseTimings.Clear();
        _phaseCurrentCode=null;
        _phaseLastElapsedMs=0;
        _phaseStopwatch.Restart();
    }
    // Closes the in-flight phase (if any) and opens a new one. Called on every progress-marker transition.
    private void MarkPhase(string phase)
    {
        if(!_phaseStopwatch.IsRunning)return;
        var now=_phaseStopwatch.ElapsedMilliseconds;
        if(_phaseCurrentCode is{}current&&!string.Equals(current,phase,StringComparison.Ordinal))
        {
            var delta=now-_phaseLastElapsedMs;
            if(delta>0)_phaseTimings.Add(new WideStageTimingDto(current,delta,0,0,null));
            _phaseLastElapsedMs=now;
        }
        _phaseCurrentCode=phase;
    }
    // Closes the final in-flight phase so the last bucket (e.g. NARROWING→response build) is recorded.
    private void FinalizePhaseTimings()
    {
        if(!_phaseStopwatch.IsRunning)return;
        var now=_phaseStopwatch.ElapsedMilliseconds;
        if(_phaseCurrentCode is{}current)
        {
            var delta=now-_phaseLastElapsedMs;
            if(delta>0)_phaseTimings.Add(new WideStageTimingDto(current,delta,0,0,null));
            _phaseLastElapsedMs=now;
        }
        _phaseStopwatch.Stop();
        // Measurement-only: emit a single per-run summary so the per-phase wall-clock breakdown is visible in
        // the host log (the slowest stages are the real parallelization candidates). Fail-soft; never affects
        // the answer. Ordered slowest-first and capped so the line stays readable.
        if(_phaseTimings.Count>0&&logger.IsEnabled(LogLevel.Information))
        {
            var totalMs=_phaseTimings.Sum(t=>t.DurationMilliseconds);
            var breakdown=string.Join(" · ",_phaseTimings
                .OrderByDescending(t=>t.DurationMilliseconds)
                .Select(t=>$"{t.StageCode} {t.DurationMilliseconds}ms ({(totalMs>0?(double)t.DurationMilliseconds/totalMs:0):P0})"));
            logger.LogInformation("Wide2 phase breakdown (total {TotalMs}ms): {Breakdown}",totalMs,breakdown);
        }
    }
    private async Task PublishProgressAsync(string phase,string readiness,bool isProvisional,string? message,CancellationToken cancellationToken)
    {
        MarkPhase(phase);
        if(string.IsNullOrEmpty(_progressCorrelationId))return;
        try
        {
            await _progressPublisher.PublishAsync(new Wide2ProgressUpdate(_progressCorrelationId,phase,_progressCompetingOutcomes,_progressIdentifiedFactors,_progressAdmittedEvidence,readiness,isProvisional,message,_progressEligibleEvidenceTypes,_progressL3EvidenceTypes),cancellationToken);
        }
        catch(Exception ex)
        {
            logger.LogDebug(ex,"Wide2 progress publish failed for {CorrelationId} at phase {Phase}.",_progressCorrelationId,phase);
        }
    }
    private const int WideUserPromptBudget=48000;
    /// <summary>Budget for the query-contract + matter-snapshot prefix of the contract context. The Domain Pack block that follows it is never cut.</summary>
    private const int ContractContextPrefixBudgetChars=9500;
    /// <summary>Answer-stage budget for the SELECTED DOMAIN PACK block. The hierarchy stages consume the pack whole; final synthesis only needs a bounded excerpt so the interpretive paths are never displaced.</summary>
    private const int AnswerDomainPackBudgetChars=6000;
    /// <summary>Option 5 per-batch budget for the SELECTED DOMAIN PACK block. Each L3 batch carries its assigned L2 parent lines (which already encode the pack targets), so only a bounded excerpt is repeated per call; the whole pack is still consumed by the L1/L2 stages.</summary>
    private const int BatchDomainPackBudgetChars=6000;
    /// <summary>Marker that opens the SELECTED DOMAIN PACK block inside the matter context; everything from here on is configuration that must reach the model intact.</summary>
    internal const string DomainPackBlockMarker="──────── SELECTED DOMAIN PACK (configuration, not evidence; dynamic hierarchy is primary) ────────";
    private const string MatterContextSectionMarker="SELECTED MATTER CONTEXT (first-class proposal input";
    // Safe ceiling for the combined system+user prompt sent to a governed AI call. It sits below the
    // configured Intelligence.Safety.MaximumInputCharacters guard (raised to 60000 in migration 0194)
    // with headroom so the large Wide answer system prompt plus the clamped user prompt never trips
    // the safety violation, while still staying well inside the model input token budget.
    private const int WideAnswerInputCeiling=58000;

    // R2 Matter-first proposal input: the immutable Matter Context Snapshot for the CURRENT run, loaded
    // once (fail-soft) at the start of SearchDynamicAsync when a LEGAL request carries a MatterId. The
    // service is scoped and processes one request end-to-end, so a per-run field is safe. Null when no
    // matter is selected (general searches) or the load failed — the pipeline then behaves exactly as
    // before. Projected (never concatenated into the user Query) into the intent/hierarchy prompts.
    private MatterContextSnapshot? _matterContext;
    private MatterIntegrityAssessment? _matterIntegrity;
    private DomainPackConceptCoverage? _domainPackConceptCoverage;
    private readonly Dictionary<string,string> _l3AssignmentResults=new(StringComparer.OrdinalIgnoreCase);
    private bool _propositionProvenancePersistenceFailed;
    private int _matterPromptIncomplete;
    // Bounded, pre-rendered projection block appended to the proposal prompts. Empty when no context.
    private string _matterContextBlock=string.Empty;
    // Per-run artifacts captured so the Factor Inventory can attach ACTUAL reference chips (admitted
    // matter-fact evidence + proposed legal authorities). Set just before the inspector is built; read
    // only by the deterministic Factor Inventory projector. Never fabricated — empty when the run
    // produced none. Scoped service => per-run fields are safe.
    private IReadOnlyList<PoloxiEvidenceDto> _factorInventoryAdmittedEvidence=[];
    private IReadOnlyList<WideProposedAuthorityDto> _factorInventoryProposedAuthorities=[];
    // Previously-persisted Decision Channel contributions (Document Evidence, Human Intelligence,
    // Investigation, External Research, Decision Contract, …) for the CURRENT matter, loaded fail-soft just
    // before the inspector is built. Same-run contributions persist AFTER the inspector, so only PRIOR runs'
    // contributions are visible here — acceptable and additive. Read only by the deterministic Factor
    // Inventory projector to attach ACTUAL CHANNEL reference chips; channel references NEVER upgrade a
    // factor's admission/verification status. Empty when no repository is wired or none are persisted.
    private IReadOnlyList<Features.Intelligence.Decision.Channels.ChannelContributionDto> _factorInventoryChannelContributions=[];
    // R3 Decision ownership: the authoritative decision intent for the CURRENT run. On an EVALUATE run a
    // supplied CurrentOutcome must NEVER become a fixed legal conclusion; on IMPLEMENT_DRAFT it is the
    // governing premise. Defaults to Evaluate so nothing is silently adopted. Per-run (scoped service).
    private DecisionIntentResolver.Resolution _decisionIntent=new(DecisionIntent.Evaluate,"No matter context.",false);
    // R3 Domain Pack verification: the resolved DB-backed pack identity for this run (id + code), proving
    // a specific pack was resolved rather than inferring it from PracticeArea. Null when unresolved.
    private Guid? _resolvedDomainPackId;
    private string? _resolvedDomainPackCode;
    // Typed matter classification (DB Legal_DecisionMatter.MatterTypeCode/Subtype/ClaimTypeCode) used by the
    // matter funnel to evaluate Evidence Type MatterTypeCodes; replaces the label-text heuristic.
    private string[] _matterTypeSignals=[];
    // Canonical Decision Outcome candidates (migration 0396) for the resolved pack. These are the DB-backed
    // first-class competing resolutions/statuses (e.g. PI C1-C5). They are injected into the candidate
    // universe at the start of the EVALUATE run so the Decision Outcome cards are never starved by the
    // emergent harvest/enumeration sources. Shared evaluation FACTORS are NOT in this set. Per-run (scoped).
    private IReadOnlyList<DecisionDomainPackOutcomeCandidateDto> _canonicalOutcomeCandidates=[];
    // Directional candidate x dimension vectors (migration 0451). Signed per-dimension influence
    // (SUPPORTS/OPPOSES/NEUTRAL/UNKNOWN + Weight + IsEssentialElement) so mirror outcomes compete by
    // opposite polarity on shared element axes instead of adding the same positive evidence to every
    // candidate. Advisory configuration; composes ON TOP of the archetype gate. Per-run (scoped).
    private IReadOnlyList<DecisionDomainPackOutcomeCandidateDimensionDto> _outcomeCandidateDimensions=[];
    // Essential/corroborating evidence requirements per outcome (migration 0451). Readiness/gap gate kept
    // separate from scored coverage; a missing requirement is a GAP, never negative evidence. Per-run (scoped).
    private IReadOnlyList<DecisionDomainPackOutcomeCandidateEvidenceRequirementDto> _outcomeCandidateEvidenceRequirements=[];
    // Independent decision contracts (migration 0451). Each is a separate landscape whose relative-support
    // denominator is computed within its own candidate set only. Per-run (scoped).
    private IReadOnlyList<DecisionDomainPackDecisionContractDto> _decisionContracts=[];
    // ADDITIVE "Use Domain Pack" mode (default OFF): captured once per run from the request toggle. When ON
    // AND a DB-backed pack resolved, the Decision Outcome competition is locked to the pack's DB-backed
    // OutcomeCandidates (no emergent/harvested/seeded outcome names survive) and the pack Dimensions seed the
    // advisory L1 axes. OFF path is byte-for-byte unchanged: none of the pack-lock logic runs. Per-run (scoped).
    private bool _useDomainPack;
    // Pack Dimension codes (e.g. LIABILITY, DUTY, BREACH, CAUSATION, DAMAGES) for the resolved pack, captured
    // only in Use Domain Pack mode as the eligible/preferred L1 scoring-axis vocabulary. Per-run (scoped).
    private IReadOnlyList<string> _packDimensionCodes=[];
    // Full DB-backed pack hierarchy tables captured only in Use Domain Pack mode. Dimensions become the
    // deterministic Level-1 branches; Concepts (factors) and EvidenceTypes become the Level-2 children
    // (siblings) grouped under their parent DimensionCode. These REPLACE the LLM intent/next-level output
    // for L1/L2 when Use Domain Pack is on; L3+ stays LLM-generated. Per-run (scoped).
    private IReadOnlyList<DecisionDomainPackDimensionDto> _packDimensions=[];
    private IReadOnlyList<DecisionDomainConceptDto> _packConcepts=[];
    private IReadOnlyList<DecisionDomainPackEvidenceTypeDto> _packEvidenceTypes=[];
    // Domain Pack mode: matter-derived presence signals (lexical corpus + directly classified document
    // evidence type codes) used to admit only catalog evidence types the matter actually exhibits at L2.
    private IReadOnlySet<string> _matterPresenceTokens=new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<string> _matterDocumentEvidenceTypeCodes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    // Option 5 (migration 0433): conditional relevance rules for the resolved pack, the run-level passage
    // index (evidence extracted ONCE per document version and reused across every L3 batch by stable
    // passage id), per-run scope ledger rows, and the per-run passage-id -> graph item lookup used to
    // validate model-cited anchors (unknown ids are dropped; fabricated anchors never persist).
    private IReadOnlyList<DecisionDomainPackRelevanceRuleDto> _packRelevanceRules=[];
    // Migration 0445: deterministic eligibility inputs (incident families, concept relations), the resolved
    // matter families and the authoritative matter jurisdiction. Every catalog target gets an explicit
    // disposition before any L2 LLM review; deterministic exclusions never reach the model or L3.
    private IReadOnlyList<DecisionDomainPackIncidentFamilyDto> _packIncidentFamilies=[];
    private IReadOnlyList<DecisionDomainConceptRelationDto> _packConceptRelations=[];
    private IReadOnlySet<string> _matterIncidentFamilies=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    // 0455: the matter's authoritative Domain Pack matter-type binding (null = no deterministic matter-type filter).
    private string? _matterDomainPackMatterTypeCode;
    // 0461 broad-type gate: canonical subtype codes belonging to the matter's broad MatterTypeCode
    // (Legal_MatterType -> Legal_MatterSubtype). Lets the deterministic Evidence Type gate exclude types
    // tagged exclusively to OTHER matter types' subtypes even when the matter has no subtype binding.
    private IReadOnlySet<string> _matterTypeSubtypeCodes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private string? _matterJurisdiction;
    private readonly Dictionary<string,string> _deterministicExclusions=new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<LegalEvidenceGraphItemDto> _matterPassageIndex=[];
    // Deterministic proposition ↔ document-evidence graph for the CURRENT matter, captured fail-soft from the
    // SAME GetMatterEvidenceGraphAsync load used for corpus merge. This is the exact linkage the Evidence tab
    // renders (atomic proposition → extracted document evidence that supports/contradicts/contextualizes it,
    // with real document/page/section/verbatim-quote/dimension/verification/confidence). It is projected
    // verbatim into the Deep Citations composer so the attorney brief grounds in the precise source anchors
    // instead of re-deriving them. Empty for matter-less (general) Deep Citations runs. Per-run (scoped service).
    private LegalMatterEvidenceGraphDto? _matterEvidenceGraph;
    private readonly List<WideBranchScopeRecord> _scopeLedger=new();
    private readonly Dictionary<string,int> _scopeLedgerByBranchCode=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,int> _scopePassageCounts=new(StringComparer.OrdinalIgnoreCase);
    // 0448: VERIFIED source assertions anchored to evidence items, per EvidenceTypeCode (routing verification state).
    private readonly Dictionary<string,int> _verifiedAssertionCountsByEvidenceType=new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _explainedParentIds=new();
    private readonly List<WidePropositionAnchorRecord> _pendingAnchors=new();
    private readonly List<WidePropositionLinkRecord> _pendingLinks=new();
    // Cumulative set of WideBranchIds that have actually been persisted via SaveWideBranchesAsync across ALL
    // levels of this run. Proposition links (DEPENDS_ON / EQUIVALENT) can reference a parent branch from an
    // EARLIER level, so validating link endpoints against only the current level is insufficient: a link whose
    // LinkedParentWideBranchId points at a branch that was dropped (unresolved-parent prune), scope-eliminated,
    // or simply saved on a prior level would violate FK_Legal_WidePropositionLink_Parent. Both endpoints must
    // exist in this set before a link row is inserted.
    private readonly HashSet<Guid> _persistedBranchIds=new();
    // 0442 per-matter Atomic Propositions: worker/call provenance per accepted L3+ child (keyed by branch id),
    // and the most recent generic hierarchy-step call (L4+ path) so deeper propositions keep model provenance.
    private readonly Dictionary<Guid,AtomicPropositionProvenance> _atomicProvenanceByBranch=new();
    private AiGenerationResult? _lastHierarchyStepCall;
    // R3 competition accountability: typed status for whether candidate competition ran on this run.
    private string? _candidateCompetitionStatus;
    // R4 Normalization Gate observability: the outcome of routing this run through the shared gate, or
    // null when the gate was not reached (non-legal, flag off, or fail-soft skip). Per-run (scoped).
    private LegalNormalizationOutcome? _legalNormalization;
    private string? _normalizationGateStatus;
    private string? _decisionReadinessStatus;
    private IReadOnlyList<string> _scoredCandidateIds=[];
    // R5 Processing Inspector capture: the exact candidate pool fed to the competition (normalized when the
    // gate replaced the raw universe, else the raw universe), the gate feature-mode (DISABLED/SHADOW/ENABLED),
    // and whether ranking completion was requested. All null/empty when no legal EVALUATE run reached them.
    private IReadOnlyCollection<string> _competitionBasis=[];
    private string? _gateMode;
    private bool _rankingCompletionRequired;


    // Model selection: Auto routes to MINI; otherwise route every wide LLM call through the requested model.
    private static string? ModelOverride(WideSearchRequest request)=>string.IsNullOrWhiteSpace(request.ModelCode)||request.ModelCode.Trim().Equals("Auto",StringComparison.OrdinalIgnoreCase)?"gpt-4.1-mini":request.ModelCode.Trim();

    // True when the user explicitly picked a model in the dropdown (anything other than empty/"Auto").
    private static bool IsExplicitModelSelection(WideSearchRequest request)=>
        !(string.IsNullOrWhiteSpace(request.ModelCode)||request.ModelCode.Trim().Equals("Auto",StringComparison.OrdinalIgnoreCase));

    // Tiered model routing (highest-leverage latency lever; DB-seeded via migration 0205).
    // Mechanical strict-JSON stages (intent, hierarchy step, query contract, candidate enumeration,
    // legal-authority proposal, information value, challenge round, candidate matrix, ABV) NEVER need a
    // reasoning model: their output is a bounded schema a fast model produces reliably and quickly, and
    // every seed/score they emit still faces the deterministic filters and evidence gates downstream.
    // Tiered fast-tier routing only applies to Auto: when the user explicitly selects a model in the
    // dropdown (e.g. gpt-6-astra) that single model is honored across EVERY stage - mechanical and
    // synthesis alike - so the selection is used all throughout and never silently downgraded.
    // When tiered routing is disabled, every stage routes through the requested model (legacy behavior).
    private static string? MechanicalModel(WideConfiguration configuration,WideSearchRequest request)=>
        request.ForceRequestedModelAllStages||IsExplicitModelSelection(request)
            ?ModelOverride(request)
            :configuration.EnableTieredModelRouting
                ?(string.IsNullOrWhiteSpace(configuration.FastModelCode)?"gpt-4.1-mini":configuration.FastModelCode.Trim())
                :ModelOverride(request);

    // Synthesis stages: honor the requested reasoning model. Auto (no explicit model) routes the
    // user-facing synthesis calls to the reasoning tier (gpt-6-astra) while the mechanical strict-JSON
    // stages stay on the fast tier (gpt-4.1-mini) - the "combination of both" the page's Model dropdown
    // exposes. An explicit model selection routes every stage through that single model instead.
    private static string? SynthesisModel(WideSearchRequest request)=>
        string.IsNullOrWhiteSpace(request.ModelCode)||request.ModelCode.Trim().Equals("Auto",StringComparison.OrdinalIgnoreCase)
            ?"gpt-6-astra"
            :request.ModelCode.Trim();

    // Deep Citation search (Legal Answer composer) synthesis model. DB-backed via
    // WideConfiguration.DeepCitationModelCode (migration 0490); an explicit model selection in the
    // page's Model dropdown still overrides it per-run so the user's pick is never downgraded.
    private static string? DeepCitationModel(WideConfiguration configuration,WideSearchRequest request)=>
        request.ForceRequestedModelAllStages||IsExplicitModelSelection(request)
            ?ModelOverride(request)
            :string.IsNullOrWhiteSpace(configuration.DeepCitationModelCode)?"gpt-5.5":configuration.DeepCitationModelCode.Trim();

    public Task<IReadOnlyCollection<WideModelOptionDto>> GetWideModelsAsync(Guid tenantId,CancellationToken cancellationToken=default)=>wideRepository.GetWideModelsAsync(tenantId,cancellationToken);

    public Task<IReadOnlyCollection<WideSearchContextDto>> GetSearchContextsAsync(Guid tenantId,CancellationToken cancellationToken=default)=>wideRepository.GetSearchContextsAsync(tenantId,cancellationToken);

    public Task<IReadOnlyCollection<LegalGroundingSettingDto>> GetLegalGroundingSettingsAsync(CancellationToken cancellationToken=default)=>wideRepository.GetLegalGroundingSettingsAsync(cancellationToken);

    public Task SaveLegalGroundingSettingAsync(SaveLegalGroundingSettingRequest request,Guid actorUserId,CancellationToken cancellationToken=default)=>wideRepository.SaveLegalGroundingSettingAsync(request,actorUserId,cancellationToken);

    public Task DeleteLegalGroundingSettingAsync(string settingKey,CancellationToken cancellationToken=default)=>wideRepository.DeleteLegalGroundingSettingAsync(settingKey,cancellationToken);

    public Task<IReadOnlyCollection<EpistemicSettingDto>> GetEpistemicSettingsAsync(Guid tenantId,CancellationToken cancellationToken=default)=>wideRepository.GetEpistemicSettingsAsync(tenantId,cancellationToken);

    public Task SaveEpistemicSettingAsync(SaveEpistemicSettingRequest request,Guid tenantId,Guid actorUserId,CancellationToken cancellationToken=default)=>wideRepository.SaveEpistemicSettingAsync(request,tenantId,actorUserId,cancellationToken);
    public Task<IReadOnlyCollection<MatterScopeSettingDto>> GetMatterScopeSettingsAsync(Guid tenantId,CancellationToken cancellationToken=default)=>wideRepository.GetMatterScopeSettingsAsync(tenantId,cancellationToken);
    public Task SaveMatterScopeSettingAsync(SaveMatterScopeSettingRequest request,Guid tenantId,Guid actorUserId,CancellationToken cancellationToken=default)=>wideRepository.SaveMatterScopeSettingAsync(request,tenantId,actorUserId,cancellationToken);

    public Task<bool> GetShowPipelineAsync(CancellationToken cancellationToken=default)=>wideRepository.GetShowPipelineAsync(cancellationToken);

    public Task SaveShowPipelineAsync(bool showPipeline,CancellationToken cancellationToken=default)=>wideRepository.SaveShowPipelineAsync(showPipeline,cancellationToken);

    public async Task<PoloxiSearchResponse> SearchWithPoloxiWideAsync(PoloxiSearchRequest request,CancellationToken cancellationToken=default)
    {
        Validate(request);
        if(request.UserId==Guid.Empty)throw new UnauthorizedAccessException("An authenticated user is required for POLOXI search.");
        var timer=Stopwatch.StartNew();
        var normalizedQuery=NormalizeQuery(request.Query).ToLowerInvariant();
        request=request with{Query=NormalizeQuery(request.Query),MaximumResults=Math.Clamp(request.MaximumResults,1,100),CorrelationId=string.IsNullOrWhiteSpace(request.CorrelationId)?$"poloxi-search-wide:{Guid.NewGuid():N}":request.CorrelationId.Trim()};
        var configuration=await repository.GetPoloxiConfigurationAsync(request.TenantId,cancellationToken);
        var capabilities=await repository.GetPoloxiCapabilitiesAsync(request.TenantId,cancellationToken);
        if(capabilities.Count==0)throw new InvalidOperationException("No active POLOXI capabilities are configured.");
        if(!request.UsePoloxiEngine)return await SearchWithoutPoloxiEngineAsync(request,capabilities,configuration,timer,cancellationToken);
        var signature=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedQuery)));
        var hierarchy=configuration.EnableHierarchyReuse?await repository.GetReusablePoloxiHierarchyAsync(request.TenantId,signature,cancellationToken):null;
        var reused=hierarchy is not null;
        if(hierarchy is null)
        {
            var generated=await GeneratePoloxiProposalAsync(request,capabilities,configuration,cancellationToken);
            var branches=ValidatePoloxiBranches(generated.Proposal,capabilities,configuration);
            hierarchy=await repository.SavePoloxiHierarchyAsync(request.TenantId,request.UserId,signature,normalizedQuery,generated.Proposal,generated.ProviderCode,generated.ModelCode,DateTime.UtcNow.AddHours(configuration.HierarchyCacheHours),branches,cancellationToken);
        }
        var validBranches=hierarchy.Branches.Where(branch=>branch.ValidationStatusCode.Equals("VALID",StringComparison.OrdinalIgnoreCase)).Take(configuration.MaximumBranches).ToArray();
        var executionId=await repository.StartPoloxiExecutionAsync(new(request.TenantId,hierarchy.HierarchyId,request.UserId,request.Query,request.CorrelationId,reused,validBranches.Length,hierarchy.Branches.Count-validBranches.Length,hierarchy.Confidence),cancellationToken);
        var evidence=new List<PoloxiEvidenceDto>();
        // Progressive narrowing: parents execute first; a child branch keeps only evidence entities its parent branch also matched.
        var branchEvidenceKeys=new Dictionary<Guid,HashSet<string>>();
        // Global-convergence bookkeeping: raw (pre-narrowing) evidence and kept count per branch, so the
        // convergence round below can distinguish "capability found nothing" from "narrowing emptied it".
        var branchOutcomes=new Dictionary<Guid,(IReadOnlyCollection<PoloxiEvidenceDto> Raw,int KeptCount)>();
        foreach(var branch in validBranches)
        {
            var capability=capabilities.First(item=>item.CapabilityCode.Equals(branch.CapabilityCode,StringComparison.OrdinalIgnoreCase));
            // Level-2 tactical retrieval is delegated to the adaptive retriever; the primary pass uses a
            // single-attempt budget so first-round behavior is identical to direct capability execution.
            var branchEvidence=(await adaptiveRetriever.RetrieveAsync(new(request,branch,capability,configuration.MaximumResults,1),cancellationToken)).Evidence;
            var rawEvidence=branchEvidence;
            // Narrow only against parents that searched the same entity type; cross-entity parents cannot share keys.
            if(branch.ParentHierarchyBranchId is{}parentId&&branchEvidenceKeys.TryGetValue(parentId,out var parentKeys)&&parentKeys.Any(key=>key.StartsWith($"{capability.EntityTypeCode}:",StringComparison.OrdinalIgnoreCase)))
                branchEvidence=branchEvidence.Where(item=>parentKeys.Contains($"{item.EntityTypeCode}:{item.EntityId:D}")).ToArray();
            branchEvidenceKeys[branch.HierarchyBranchId]=branchEvidence.Select(item=>$"{item.EntityTypeCode}:{item.EntityId:D}").ToHashSet(StringComparer.OrdinalIgnoreCase);
            branchOutcomes[branch.HierarchyBranchId]=(rawEvidence,branchEvidence.Count);
            evidence.AddRange(branchEvidence);
        }
        // GRIP-style global-convergence round (single, budgeted): per-branch retrieval finishing is not the
        // same as the decision being resolved. If a decision-critical branch (highest hierarchy confidence
        // first) ended with zero supporting evidence, invest one targeted recovery attempt per branch:
        //   1. If progressive narrowing emptied a branch that DID retrieve evidence, readmit the raw evidence
        //      (same approved deterministic capability; narrowing is a precision heuristic, not an admission gate).
        //   2. Otherwise retry the capability once with a deterministic alternate approved term.
        // Admission gates are never lowered: every readmission/retry stays inside AUTHORIZED_SEARCH_DOCUMENT
        // capabilities and their approved terms, adds no LLM calls, and is bounded by MaxConvergenceRetrievals.
        var recoveries=new Dictionary<Guid,(string OutcomeCode,int RecoveredCount,string? AlternateSearchText)>();
        foreach(var branch in validBranches.Where(item=>branchOutcomes[item.HierarchyBranchId].KeptCount==0).OrderByDescending(item=>item.Confidence).ThenBy(item=>item.SortOrder).Take(MaxConvergenceRetrievals))
        {
            var capability=capabilities.First(item=>item.CapabilityCode.Equals(branch.CapabilityCode,StringComparison.OrdinalIgnoreCase));
            var raw=branchOutcomes[branch.HierarchyBranchId].Raw;
            var packet=raw.Count>0?new PoloxiEvidencePacket(raw,0,null):await adaptiveRetriever.RetrieveAsync(new(request,branch,capability,configuration.MaximumResults,2),cancellationToken);
            if(packet.Evidence.Count==0)continue;
            recoveries[branch.HierarchyBranchId]=(raw.Count>0?"RECOVERED_READMITTED":"RECOVERED_ALTERNATE_TERM",packet.Evidence.Count,packet.AlternateSearchText);
            branchEvidenceKeys[branch.HierarchyBranchId]=packet.Evidence.Select(item=>$"{item.EntityTypeCode}:{item.EntityId:D}").ToHashSet(StringComparer.OrdinalIgnoreCase);
            evidence.AddRange(packet.Evidence);
        }
        var ranked=RankEvidence(evidence,request,configuration);
        string? explanation=null;
        var explanationStatus="NOT_REQUESTED";
        if(request.IncludeExplanation&&ranked.Length>0)
        {
            try
            {
                var grounding=string.Join('\n',ranked.Take(12).Select((item,index)=>$"[{index+1}] {item.Title} ({string.Join(", ",item.MatchedBranches)}): {item.Excerpt}"));
                var result=await aiProviderRouter.GenerateAsync(request.TenantId,"INTELLIGENCE_POLOXI_EXPLANATION",await promptCatalog.GetSystemPromptAsync(request.TenantId,IntelligencePromptCodes.WidePoloxiExplanation,cancellationToken),$"Question: {request.Query}\nValidated concept: {hierarchy.DisplayName}\nEvidence:\n{grounding}",null,request.CorrelationId,new("Intelligence",null,null,request.Query,"POLOXI_EVIDENCE",executionId,request.CorrelationId,"Intelligent Search Wide"),cancellationToken:cancellationToken);
                explanation=result.Content;
                explanationStatus="COMPLETED";
            }
            catch(Exception exception) when(exception is AiProviderUnavailableException or TimeoutException)
            {
                explanationStatus="UNAVAILABLE";
            }
        }
        timer.Stop();
        await repository.CompletePoloxiExecutionAsync(request.TenantId,request.UserId,executionId,hierarchy.HierarchyId,ranked,explanationStatus,explanation,timer.ElapsedMilliseconds,cancellationToken);
        // Convergence observability: one POLOXI.ExecutionBranchOutcome row per valid branch recording
        // whether it was supported first-pass, recovered (readmitted/alternate term), or left unresolved.
        var outcomeRecords=validBranches.Select(branch=>
        {
            var (raw,kept)=branchOutcomes[branch.HierarchyBranchId];
            var recovery=recoveries.TryGetValue(branch.HierarchyBranchId,out var found)?found:default((string OutcomeCode,int RecoveredCount,string? AlternateSearchText)?);
            var outcomeCode=kept>0?"SUPPORTED":recovery?.OutcomeCode??"UNRESOLVED";
            return new PoloxiBranchOutcomeRecord(branch.HierarchyBranchId,outcomeCode,raw.Count,kept,recovery?.RecoveredCount??0,recovery?.AlternateSearchText);
        }).ToArray();
        await wideRepository.SavePoloxiBranchOutcomesAsync(request.TenantId,request.UserId,executionId,outcomeRecords,cancellationToken);
        // Authoritative hierarchy lineage (context-gated, fail-soft): persist this accepted POLOXI run as an
        // immutable Legal_HierarchyExecution only when it carries a real Decision Contract context.
        await RecordAcceptedHierarchyAsync(request.TenantId,request.UserId,request.DecisionMatterId,request.DecisionContractId,request.DecisionContractVersion,hierarchy.Branches,hierarchy.GeneratedByModelCode,executionId.ToString("N"),cancellationToken);
        return new(executionId,hierarchy.HierarchyId,request.Query,hierarchy.ConceptCode,hierarchy.DisplayName,hierarchy.VersionNumber,reused,hierarchy.Confidence,hierarchy.Branches,ranked,explanation,explanationStatus,timer.ElapsedMilliseconds);
    }

    // 'POLOXI Engine' filter disabled: bypass LLM hierarchy generation, cache reuse, and execution persistence.
    // Runs the same deterministic authorized capability searches directly against every active capability.
    private async Task<PoloxiSearchResponse> SearchWithoutPoloxiEngineAsync(PoloxiSearchRequest request,IReadOnlyCollection<PoloxiCapabilityDto> capabilities,PoloxiConfiguration configuration,Stopwatch timer,CancellationToken cancellationToken)
    {
        var branches=capabilities.OrderBy(capability=>capability.SortOrder).Take(configuration.MaximumBranches).Select((capability,index)=>new PoloxiBranchRecord(Guid.NewGuid(),null,capability.CapabilityCode,capability.DisplayName,"Direct authorized search without POLOXI hierarchy.",capability.CapabilityCode,"VALID","POLOXI engine bypassed by request filter.",request.Query,capability.SupportsRecency,1m,index+1)).ToArray();
        var evidence=new List<PoloxiEvidenceDto>();
        foreach(var branch in branches)
        {
            var capability=capabilities.First(item=>item.CapabilityCode.Equals(branch.CapabilityCode,StringComparison.OrdinalIgnoreCase));
            evidence.AddRange(await repository.ExecutePoloxiBranchAsync(request,branch,capability,configuration.MaximumResults,cancellationToken));
        }
        var ranked=RankEvidence(evidence,request,configuration);
        timer.Stop();
        return new(Guid.Empty,Guid.Empty,request.Query,"DIRECT_SEARCH","Direct authorized search (POLOXI engine off)",0,false,1m,branches,ranked,null,"NOT_REQUESTED",timer.ElapsedMilliseconds);
    }

    private static PoloxiEvidenceDto[] RankEvidence(List<PoloxiEvidenceDto> evidence,PoloxiSearchRequest request,PoloxiConfiguration configuration)=>evidence.GroupBy(item=>$"{item.EntityTypeCode}:{item.EntityId:D}",StringComparer.OrdinalIgnoreCase).Select(group=>
    {
        var first=group.OrderByDescending(item=>item.RelevanceScore).First();
        var branchNames=group.SelectMany(item=>item.MatchedBranches).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var score=Math.Clamp(group.Max(item=>item.RelevanceScore)+Math.Min(.20m,(branchNames.Length-1)*.05m),0,1);
        return first with{RelevanceScore=score,MatchedBranches=branchNames};
    }).OrderByDescending(item=>item.RelevanceScore).ThenBy(item=>item.Title).Take(Math.Min(request.MaximumResults,configuration.MaximumResults)).Select((item,index)=>item with{RankNumber=index+1}).ToArray();

    private async Task<(PoloxiHierarchyProposal Proposal,string ProviderCode,string ModelCode)> GeneratePoloxiProposalAsync(PoloxiSearchRequest request,IReadOnlyCollection<PoloxiCapabilityDto> capabilities,PoloxiConfiguration configuration,CancellationToken cancellationToken)
    {
        // Feature-flagged parallel path. Legacy WIDE_POLOXI_HIERARCHY remains the default; the semantic
        // engine is only used when Intelligence.Poloxi.EnableSemanticProposal is enabled. On any failure the
        // semantic path deterministically falls back to legacy so runtime results never regress.
        if(configuration.EnableSemanticProposal)
        {
            try
            {
                return await GenerateSemanticPoloxiProposalAsync(request,capabilities,configuration,cancellationToken);
            }
            catch(OperationCanceledException)
            {
                throw;
            }
            catch(Exception)
            {
                // Fall through to the legacy path; the semantic proposal must never make Wide worse than baseline.
            }
        }
        return await GenerateLegacyPoloxiProposalAsync(request,capabilities,configuration,cancellationToken);
    }

    private async Task<(PoloxiHierarchyProposal Proposal,string ProviderCode,string ModelCode)> GenerateLegacyPoloxiProposalAsync(PoloxiSearchRequest request,IReadOnlyCollection<PoloxiCapabilityDto> capabilities,PoloxiConfiguration configuration,CancellationToken cancellationToken)
    {
        var schema="""
{
  "type": "object",
  "$defs": {
    "branch": {
      "type": "object",
      "properties": {
        "branchCode": { "type": "string" },
        "displayName": { "type": "string" },
        "condition": { "type": "string" },
        "capabilityCode": { "type": ["string", "null"] },
        "searchText": { "type": ["string", "null"] },
        "orderByRecency": { "type": "boolean" },
        "confidence": { "type": "number" },
        "children": {
          "type": "array",
          "items": { "$ref": "#/$defs/branch" }
        }
      },
      "required": ["branchCode", "displayName", "condition", "capabilityCode", "searchText", "orderByRecency", "confidence", "children"],
      "additionalProperties": false
    }
  },
  "properties": {
    "conceptCode": { "type": "string" },
    "displayName": { "type": "string" },
    "confidence": { "type": "number" },
    "branches": {
      "type": "array",
      "maxItems": 12,
      "items": { "$ref": "#/$defs/branch" }
    }
  },
  "required": ["conceptCode", "displayName", "confidence", "branches"],
  "additionalProperties": false
}
""";
        var catalog=string.Join('\n',capabilities.Select(capability=>$"{capability.CapabilityCode}: {capability.Description}; approved terms: {string.Join(", ",capability.ApprovedTerms)}; recency: {capability.SupportsRecency}"));
        var result=await aiProviderRouter.GenerateAsync(request.TenantId,"INTELLIGENCE_POLOXI_HIERARCHY",await promptCatalog.GetSystemPromptAsync(request.TenantId,IntelligencePromptCodes.WidePoloxiHierarchy,cancellationToken),$"Question: {request.Query}\nMaximum branches: {configuration.MaximumBranches}\nApproved capability catalog:\n{catalog}",schema,request.CorrelationId,new("Intelligence",null,null,request.Query,"POLOXI_HIERARCHY",null,request.CorrelationId,"Intelligent Search Wide"),cancellationToken:cancellationToken);
        var proposal=JsonSerializer.Deserialize<PoloxiHierarchyProposal>(result.Content,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new ValidationException("The POLOXI hierarchy response was empty.");
        return (proposal,result.ProviderCode,result.ModelCode);
    }

    // Semantic proposal path (feature-flagged). Stage 1 calls WIDE_SEMANTIC_PROPOSAL to produce a rich
    // semantic forest + global candidate universe. Because that contract intentionally omits enterprise
    // grounding, Stage 2 calls WIDE_SEMANTIC_GROUNDING to map each flattened branch to an approved
    // capability + approved search term. The result is adapted into the legacy PoloxiHierarchyProposal so
    // all downstream evidence retrieval, narrowing, ranking, and persistence are unchanged.
    private async Task<(PoloxiHierarchyProposal Proposal,string ProviderCode,string ModelCode)> GenerateSemanticPoloxiProposalAsync(PoloxiSearchRequest request,IReadOnlyCollection<PoloxiCapabilityDto> capabilities,PoloxiConfiguration configuration,CancellationToken cancellationToken)
    {
        const string proposalSchema="""
{
  "type": "object",
  "$defs": {
    "branch": {
      "type": "object",
      "properties": {
        "branchId": { "type": "string" },
        "parentId": { "type": ["string", "null"] },
        "level": { "type": ["integer", "null"] },
        "label": { "type": "string" },
        "semanticQuestion": { "type": ["string", "null"] },
        "interpretation": { "type": ["string", "null"] },
        "whyMaterial": { "type": ["string", "null"] },
        "capabilityCode": { "type": ["string", "null"] },
        "searchText": { "type": ["string", "null"] },
        "orderByRecency": { "type": "boolean" },
        "children": { "type": "array", "items": { "$ref": "#/$defs/branch" } }
      },
      "required": ["branchId", "parentId", "level", "label", "semanticQuestion", "interpretation", "whyMaterial", "capabilityCode", "searchText", "orderByRecency", "children"],
      "additionalProperties": false
    }
  },
  "properties": {
    "schemaVersion": { "type": "string" },
    "queryUnderstanding": { "type": ["string", "null"] },
    "semanticRoots": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "rootId": { "type": "string" },
          "rootKind": { "type": ["string", "null"] },
          "ambiguityType": { "type": ["string", "null"] },
          "label": { "type": "string" },
          "semanticQuestion": { "type": ["string", "null"] },
          "whyOutcomeRelevant": { "type": ["string", "null"] },
          "children": { "type": "array", "items": { "$ref": "#/$defs/branch" } }
        },
        "required": ["rootId", "rootKind", "ambiguityType", "label", "semanticQuestion", "whyOutcomeRelevant", "children"],
        "additionalProperties": false
      }
    },
    "candidates": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "candidateId": { "type": "string" },
          "resolution": { "type": "string" },
          "candidateType": { "type": ["string", "null"] },
          "rationaleSummary": { "type": ["string", "null"] }
        },
        "required": ["candidateId", "resolution", "candidateType", "rationaleSummary"],
        "additionalProperties": false
      }
    },
    "proposalSummary": { "type": ["string", "null"] }
  },
  "required": ["schemaVersion", "queryUnderstanding", "semanticRoots", "candidates", "proposalSummary"],
  "additionalProperties": false
}
""";
        var catalog=string.Join('\n',capabilities.Select(capability=>$"{capability.CapabilityCode}: {capability.Description}; approved terms: {string.Join(", ",capability.ApprovedTerms)}; recency: {capability.SupportsRecency}"));
        var proposalResult=await aiProviderRouter.GenerateAsync(request.TenantId,"INTELLIGENCE_POLOXI_HIERARCHY",await promptCatalog.GetSystemPromptAsync(request.TenantId,IntelligencePromptCodes.WideSemanticProposal,cancellationToken),$"Question: {request.Query}\nMaximum branches: {configuration.MaximumBranches}\nApproved capability catalog:\n{catalog}",proposalSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"POLOXI_SEMANTIC_PROPOSAL",null,request.CorrelationId,"Intelligent Search Wide"),cancellationToken:cancellationToken);
        var semantic=JsonSerializer.Deserialize<SemanticProposalResult>(proposalResult.Content,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new ValidationException("The POLOXI semantic proposal response was empty.");

        // Flatten the semantic forest into legacy two-level branches (root -> immediate children), which is
        // the shape ValidatePoloxiBranches and progressive narrowing operate on. Grounding
        // (capabilityCode + searchText + orderByRecency) is produced inline by WIDE_SEMANTIC_PROPOSAL v1.1,
        // so no second grounding LLM call is required.
        var flattened=FlattenSemanticProposal(semantic,configuration.MaximumBranches);
        if(flattened.Count==0)throw new ValidationException("The POLOXI semantic proposal produced no branches.");

        var proposal=AdaptSemanticProposal(semantic,flattened);
        // Quality floor: the semantic path must never yield an evidence-free result that is inferior to the
        // legacy path. If the inline grounding produced no branch that a validated approved capability can
        // ground, throw so GeneratePoloxiProposalAsync deterministically falls back to WIDE_POLOXI_HIERARCHY.
        var groundedBranchCount=ValidatePoloxiBranches(proposal,capabilities,configuration).Count(branch=>branch.ValidationStatusCode.Equals("VALID",StringComparison.OrdinalIgnoreCase));
        if(groundedBranchCount==0)throw new ValidationException("The POLOXI semantic proposal produced no grounded branches.");
        return (proposal,proposalResult.ProviderCode,proposalResult.ModelCode);
    }

    private sealed record FlattenedSemanticBranch(string BranchCode,string DisplayName,string Condition,decimal Confidence,string? ParentBranchCode,string? CapabilityCode,string? SearchText,bool OrderByRecency);

    private static IReadOnlyList<FlattenedSemanticBranch> FlattenSemanticProposal(SemanticProposalResult semantic,int maximumBranches)
    {
        var result=new List<FlattenedSemanticBranch>();
        var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string MakeCode(string? candidate,string fallback)
        {
            var baseCode=NormalizeCode(string.IsNullOrWhiteSpace(candidate)?fallback:candidate!);
            if(string.IsNullOrWhiteSpace(baseCode))baseCode=NormalizeCode(fallback);
            var code=baseCode;
            var suffix=1;
            while(!used.Add(code)){code=$"{baseCode}_{suffix++}";}
            return code;
        }
        foreach(var root in semantic.SemanticRoots??[])
        {
            if(result.Count>=maximumBranches)break;
            var rootCode=MakeCode(root.RootId ?? root.Label,$"ROOT_{result.Count+1}");
            result.Add(new(rootCode,(root.Label??rootCode).Trim(),(root.SemanticQuestion??root.WhyOutcomeRelevant??root.Label??rootCode).Trim(),0.7m,null,null,null,false));
            foreach(var child in root.Children??[])
            {
                if(result.Count>=maximumBranches)break;
                var childCode=MakeCode(child.BranchId ?? child.Label,$"{rootCode}_C{result.Count+1}");
                result.Add(new(childCode,(child.Label??childCode).Trim(),(child.SemanticQuestion??child.Interpretation??child.WhyMaterial??child.Label??childCode).Trim(),0.65m,rootCode,string.IsNullOrWhiteSpace(child.CapabilityCode)?null:child.CapabilityCode!.Trim(),string.IsNullOrWhiteSpace(child.SearchText)?null:child.SearchText!.Trim(),child.OrderByRecency));
            }
        }
        return result;
    }

    private static PoloxiHierarchyProposal AdaptSemanticProposal(SemanticProposalResult semantic,IReadOnlyList<FlattenedSemanticBranch> flattened)
    {
        PoloxiProposedBranch Build(FlattenedSemanticBranch branch)
        {
            var children=flattened.Where(child=>string.Equals(child.ParentBranchCode,branch.BranchCode,StringComparison.OrdinalIgnoreCase)).Select(Build).ToArray();
            return new(branch.BranchCode,branch.DisplayName,branch.Condition,branch.CapabilityCode,branch.SearchText,branch.OrderByRecency,branch.Confidence,children);
        }
        var rootBranches=flattened.Where(branch=>branch.ParentBranchCode is null).Select(Build).ToArray();
        var conceptCode=NormalizeCode(semantic.SemanticRoots?.FirstOrDefault()?.RootId ?? "SEMANTIC_PROPOSAL");
        var displayName=string.IsNullOrWhiteSpace(semantic.QueryUnderstanding)?"Semantic Proposal":semantic.QueryUnderstanding!.Trim();
        return new(conceptCode,displayName,0.7m,rootBranches);
    }

    private static IReadOnlyCollection<PoloxiBranchRecord> ValidatePoloxiBranches(PoloxiHierarchyProposal proposal,IReadOnlyCollection<PoloxiCapabilityDto> capabilities,PoloxiConfiguration configuration)
    {
        var validated=new List<PoloxiBranchRecord>();
        void Visit(PoloxiProposedBranch branch,Guid? parentId)
        {
            if(validated.Count>=configuration.MaximumBranches)return;
            var id=Guid.NewGuid();
            var capability=capabilities.FirstOrDefault(item=>item.CapabilityCode.Equals(branch.CapabilityCode,StringComparison.OrdinalIgnoreCase));
            var confidence=Math.Clamp(branch.Confidence,0,1);
            var valid=capability is not null&&capability.ExecutionHandlerCode.Equals("AUTHORIZED_SEARCH_DOCUMENT",StringComparison.OrdinalIgnoreCase)&&confidence>=Math.Max(configuration.MinimumBranchConfidence,capability.MinimumConfidence)&&(!branch.OrderByRecency||capability.SupportsRecency);
            var searchText=valid?NormalizePoloxiSearchText(branch.SearchText,capability!):null;
            validated.Add(new(id,parentId,NormalizeCode(branch.BranchCode),branch.DisplayName.Trim(),branch.Condition.Trim(),capability?.CapabilityCode,valid?"VALID":"UNSUPPORTED",valid?"Grounded by an approved deterministic capability.":"No approved capability can deterministically ground this branch.",searchText,valid&&branch.OrderByRecency,confidence,validated.Count+1));
            foreach(var child in branch.Children??[])Visit(child,id);
        }
        foreach(var branch in proposal.Branches??[])Visit(branch,null);
        return validated;
    }

    private static string NormalizePoloxiSearchText(string? searchText,PoloxiCapabilityDto capability)
    {
        if(string.IsNullOrWhiteSpace(searchText))return string.Empty;
        var normalized=searchText.Trim();
        return capability.ApprovedTerms.FirstOrDefault(term=>normalized.Contains(term,StringComparison.OrdinalIgnoreCase))??string.Empty;
    }

    // Retrieval budget for the global-convergence round: at most this many zero-evidence branches get one
    // extra recovery attempt each, keeping the worst case bounded and the latency comparable to one level.
    // The recovery tactic itself (deterministic alternate-approved-term retry) lives in the registered
    // IAdaptiveRetriever implementation (StandardPoloxiRetriever).
    private const int MaxConvergenceRetrievals=4;

    private static string NormalizeCode(string value)=>new(value.Trim().ToUpperInvariant().Select(character=>char.IsLetterOrDigit(character)?character:'_').ToArray());
    private static string NormalizeQuery(string query)=>string.Join(' ',query.Trim().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));

    // V3.5 Candidate-Seeking Retrieval Queries: the previous retrieval query was the FULL user query
    // (often a multi-sentence paragraph) concatenated with the branch name. Long conversational
    // queries return generic advice articles that name few concrete entities, so candidate discovery
    // starved (3 candidates for a nationwide search space) and few deciding factors were evidence-
    // backed (LIMITED EVIDENCE). Search engines reward short keyword queries that match listicle
    // titles ("best cities software developer buy home good schools"). Deterministic distillation:
    // keep content keywords of the query (stopwords/filler dropped, first-seen order, capped),
    // append the branch display name VERBATIM - ComputeEvidenceSupport matches snippets to branches
    // via snippet.Query.Contains(branch.DisplayName), so the branch name must survive intact.
    private static string BuildCandidateSeekingQuery(string query,string branchDisplayName)
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keywords=new List<string>();
        foreach(var raw in query.Split([' ','\t','\n','\r',',',';','/','(',')',':','.','?','!','"','\''],StringSplitOptions.RemoveEmptyEntries))
        {
            var token=raw.Trim('-','—','$');
            if(token.Length<3||RetrievalQueryStopwords.Contains(token))continue;
            if(!seen.Add(token))continue;
            keywords.Add(token);
            if(keywords.Count==8)break;
        }
        var distilled=keywords.Count==0?NormalizeQuery(query):string.Join(' ',keywords);
        return NormalizeQuery($"{distilled} {branchDisplayName}").ToLowerInvariant();
    }

    // Defect C (legal grounding fallback): when authority extraction finds no named case/statute/CFR
    // citation in a branch, the generic concept query (whole user question + branch name) is too
    // diluted to return verifiable authorities. This builds a DOCTRINAL query instead: it draws the
    // decisive doctrinal terms from the branch's own interpretation (DisplayName + Interpretation +
    // SearchText) and pairs them with the distinctive legal terms of the user's question, so the
    // missing doctrinal information is routed into targeted CourtListener/GovInfo searches. Isolated to
    // the legal retrieval layer; deterministic; falls back to the concept query when nothing distinctive
    // remains.
    private static string BuildDoctrinalFallbackQuery(string query,WideBranchRecord branch)
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var doctrinal=new List<string>();
        void Harvest(string? source,int limit)
        {
            if(string.IsNullOrWhiteSpace(source))return;
            foreach(var raw in source.Split([' ','\t','\n','\r',',',';','/','(',')',':','.','?','!','"','\''],StringSplitOptions.RemoveEmptyEntries))
            {
                var token=raw.Trim('-','—','$','§');
                if(token.Length<3||RetrievalQueryStopwords.Contains(token))continue;
                if(!seen.Add(token))continue;
                doctrinal.Add(token);
                if(doctrinal.Count>=limit)break;
            }
        }
        // Branch doctrine first (the decisive interpretation this branch represents), then the user's
        // distinctive legal terms, so retrieval leads with doctrine rather than generic phrasing.
        Harvest(branch.DisplayName,6);
        Harvest(branch.Interpretation,10);
        Harvest(branch.SearchText,12);
        Harvest(query,16);
        if(doctrinal.Count==0)return BuildCandidateSeekingQuery(query,branch.DisplayName);
        return NormalizeQuery(string.Join(' ',doctrinal.Take(12))).ToLowerInvariant();
    }

    // Explicit branch attribution: stamp the stable BranchId (+display name) that ComputeEvidenceSupport
    // uses to link a snippet to its branch. Also keeps snippet.Query aligned to the attribution query so
    // the legacy query-substring fallback still works for legacy rows and non-legal snippets.
    private static WideExternalKnowledgeSnippet StampBranch(WideExternalKnowledgeSnippet snippet,WideBranchRecord branch,string attributionQuery)=>
        snippet with{Query=attributionQuery,BranchId=branch.WideBranchId,BranchDisplayName=branch.DisplayName};


    // V3.5: conversational filler that never helps a keyword search. Content words (city, housing,
    // crime, developer, numbers, place names) always survive.
    private static readonly HashSet<string> RetrievalQueryStopwords=new(StringComparer.OrdinalIgnoreCase)
    {
        "the","and","for","with","that","this","these","those","them","they","their","there","then",
        "what","which","when","where","who","whom","whose","why","how","would","could","should","shall",
        "will","can","may","might","must","have","has","had","having","are","was","were","been","being",
        "not","but","however","although","though","while","because","since","about","into","onto","upon",
        "from","over","under","between","among","during","before","after","above","below","some","any",
        "all","every","each","both","few","more","most","other","another","such","very","really","quite",
        "rather","also","too","than","like","want","wants","wanted","need","needs","needed","prefer",
        "prefers","preferred","consider","considering","assume","tell","give","please","currently",
        "planning","plan","looking","somewhere","overall","good","best","strong","reasonable","quality",
        "manageable","important","equally","factor","factors","trade-offs","tradeoffs","candidates",
        "rather","instead","us","our","we","you","your","she","he","its"
    };
    private static void Validate(object request){var context=new ValidationContext(request);Validator.ValidateObject(request,context,true);foreach(var property in request.GetType().GetProperties().Where(x=>x.PropertyType==typeof(Guid))){if((Guid)(property.GetValue(request)??Guid.Empty)==Guid.Empty)throw new ValidationException($"{property.Name} is required.");}}

    // ---------------------------------------------------------------------------------------------------
    // Dynamic progressive disambiguation pipeline:
    // Ambiguous Intent -> Dynamic LLM Hierarchy (problem-specific, level-by-level) -> Progressive
    // Disambiguation -> Enterprise Grounding -> Candidate Elimination -> Confidence -> Verified Answer.
    // Depth is unbounded; the LLM decides when narrowing is no longer relevant. DB-backed circuit breakers
    // (AbsoluteDepthCeiling, MaximumTotalLlmCalls) only guard against runaway cost.
    // ---------------------------------------------------------------------------------------------------
    public async Task<WideSearchResponse> SearchDynamicAsync(WideSearchRequest request,CancellationToken cancellationToken=default)
    {
        Validate(request);
        if(request.UserId==Guid.Empty)throw new UnauthorizedAccessException("An authenticated user is required for Wide search.");
        var timer=Stopwatch.StartNew();
        request=request with{Query=NormalizeQuery(request.Query),MaximumResults=Math.Clamp(request.MaximumResults,1,100),CorrelationId=string.IsNullOrWhiteSpace(request.CorrelationId)?$"wide-search:{Guid.NewGuid():N}":request.CorrelationId.Trim(),ContextCode=string.IsNullOrWhiteSpace(request.ContextCode)?WideSearchContexts.General:request.ContextCode.Trim().ToUpperInvariant()};
        // V3.4 server-side continuation state: when the client presents a continuation token
        // (ParentWideExecutionId) the epistemic chain is derived from the persisted parent execution
        // row - original query text, clarification round, prior intent entropy, answer kind, and
        // clarification target. Client-carried fields are overridden, never trusted, so a tampered
        // or buggy client cannot corrupt round math, gain math, or kind routing. Tenant scoping is
        // enforced in the lookup; an unknown/foreign id degrades to the legacy client-carried path.
        WideContinuationState? continuationState=null;
        if(request.ParentWideExecutionId is{}parentExecutionId&&!string.IsNullOrWhiteSpace(request.ClarificationAnswer))
        {
            try{continuationState=await wideRepository.GetWideContinuationStateAsync(request.TenantId,parentExecutionId,cancellationToken);}
            catch(Exception)when(!cancellationToken.IsCancellationRequested){/* fail-soft to client-carried fields */}
            if(continuationState is not null)
                request=request with
                {
                    Query=NormalizeQuery(continuationState.QueryText),
                    ClarificationRound=continuationState.ClarificationRound+1,
                    PriorIntentEntropy=continuationState.IntentEntropy??request.PriorIntentEntropy,
                    OriginalAnswerKind=continuationState.AnswerKindCode??request.OriginalAnswerKind,
                    ClarificationTarget=continuationState.ClarificationTarget??request.ClarificationTarget
                };
        }
        // V2.8 clarification continuation: a follow-up answer is appended as an added constraint so the
        // pipeline reweights interpretations instead of restarting blind. The clarified query flows through
        // the query contract, hierarchy, grounding, and candidate competition like any hard constraint.
        // V2.8.5: the round counter is normalized here so a continuation execution is ALWAYS at least
        // round 1 even when the caller forgot to increment — round math must never trust the client alone.
        if(!string.IsNullOrWhiteSpace(request.ClarificationAnswer))
        {
            request=request with{Query=WideQueryFusion.Compose(request.Query,request.ClarificationTarget,request.ClarificationAnswer),ClarificationRound=Math.Max(request.ClarificationRound,1)};
        }
        // R2 Matter-first proposal input: load ONE immutable Matter Context Snapshot for this run when a
        // LEGAL request carries a MatterId. The snapshot is a projected INPUT to the proposal prompts; the
        // user Query is preserved verbatim above and is never suppressed by it. Loading is fail-soft — an
        // unavailable/foreign matter degrades to the standard (matter-less) pipeline. Tenant-scoped.
        _matterContext=null;
        _matterIntegrity=null;
        _domainPackConceptCoverage=null;
        _propositionProvenancePersistenceFailed=false;
        _matterPromptIncomplete=0;
        _matterContextBlock=string.Empty;
        _decisionIntent=new(DecisionIntent.Evaluate,"No matter context.",false);
        _resolvedDomainPackId=null;
        _resolvedDomainPackCode=null;
        _matterTypeSignals=[];
        _useDomainPack=false;
        _packDimensionCodes=[];
        _packDimensions=[];
        _packConcepts=[];
        _packEvidenceTypes=[];
        _matterPresenceTokens=new HashSet<string>(StringComparer.Ordinal);
        _matterDocumentEvidenceTypeCodes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _packRelevanceRules=[];
        _packIncidentFamilies=[];
        _packConceptRelations=[];
        _matterIncidentFamilies=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _matterDomainPackMatterTypeCode=null;
        _matterTypeSubtypeCodes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _matterJurisdiction=null;
        _deterministicExclusions.Clear();
        _matterPassageIndex=[];
        _matterEvidenceGraph=null;
        _scopeLedger.Clear();
        _l3AssignmentResults.Clear();
        _scopeLedgerByBranchCode.Clear();
        _scopePassageCounts.Clear();
        _verifiedAssertionCountsByEvidenceType.Clear();
        _explainedParentIds.Clear();
        _pendingAnchors.Clear();
        _pendingLinks.Clear();
        _persistedBranchIds.Clear();
        _atomicProvenanceByBranch.Clear();
        _lastHierarchyStepCall=null;
        ResetMatterFunnelState();
        _canonicalOutcomeCandidates=[];
        _outcomeCandidateDimensions=[];
        _outcomeCandidateEvidenceRequirements=[];
        _decisionContracts=[];
        _candidateCompetitionStatus=null;
        _legalNormalization=null;
        _factBindingValidator=null;
        _factBindingSemanticProbe=null;
        _normalizationGateStatus=null;
        _decisionReadinessStatus=null;
        _scoredCandidateIds=[];
        _competitionBasis=[];
        _gateMode=null;
        _rankingCompletionRequired=false;
        // Real-time cockpit feed: reset the running KPI counters for this run and announce the first
        // provisional phase so the console fills in immediately after "Disambiguate & Answer" is clicked.
        _progressCorrelationId=request.CorrelationId??string.Empty;
        _progressCompetingOutcomes=0;
        _progressIdentifiedFactors=0;
        _progressAdmittedEvidence=0;
        _progressEligibleEvidenceTypes=0;
        _progressL3EvidenceTypes=0;
        ResetPhaseTimings();
        await PublishProgressAsync("ANALYZING","Analyzing…",true,"Interpreting the question",cancellationToken);
        // 'POLOXI Engine' filter disabled: pure LLM answer, no hierarchy, grounding, or elimination.
        if(!request.UsePoloxiEngine)return await SearchLlmOnlyAsync(request,timer,cancellationToken);
        // Matter context is only projected into the POLOXI proposal prompts, so load it after the LLM-only
        // short-circuit to avoid a wasted lookup on the raw passthrough path.
        if(request.MatterId is{}matterId&&matterId!=Guid.Empty&&string.Equals(request.ContextCode,WideSearchContexts.Legal,StringComparison.OrdinalIgnoreCase))
        {
            _matterIntegrity=MatterIntegrityEvaluator.Evaluate(null);
            await LoadMatterContextAsync(request.TenantId,matterId,request.Query,request.UseDomainPack,cancellationToken);
        }
        var configuration=await wideRepository.GetWideConfigurationAsync(request.TenantId,cancellationToken);
        // Page-scoped Blended Score dial (/legal/personalinjury_decision2): when the request carries a
        // per-run MatterScopeOutThreshold override, it replaces the tenant/platform configured value for
        // THIS run only (clamped to [0,1]). Protected targets and USER decisions are unaffected downstream.
        if(request.MatterScopeOutThresholdOverride is{}thresholdOverride)
            configuration=configuration with{MatterScopeOutThreshold=Math.Clamp(thresholdOverride,0m,1m)};
        // Wide search is knowledge-only: it never grounds branches against AMS enterprise records.
        // An empty capability catalog forces every branch onto the INTERPRETIVE reasoning path.
        var capabilities=Array.Empty<PoloxiCapabilityDto>();
        var executionId=await wideRepository.StartWideExecutionAsync(new(request.TenantId,request.UserId,request.Query,request.CorrelationId){ParentWideExecutionId=continuationState?.WideExecutionId,MatterId=request.MatterId},cancellationToken);
        var llmCalls=0;
        var allBranches=new List<WideBranchRecord>();
        var evidence=new List<PoloxiEvidenceDto>();
        var branchEvidenceKeys=new Dictionary<Guid,HashSet<string>>();
        var depth=0;
        var terminationReason="LLM_COMPLETE";
        // Domain Pack L3 complete-coverage audit flag: set when any in-scope L2 parent ended the L3 stage
        // without propositions or an explained outcome; overrides the natural termination code on completion.
        var l3CoverageIncomplete=false;
        var aggregateConfidence=0m;
        // Legal decision EVALUATE runs must decompose broad L1/L2 evaluation dimensions into atomic,
        // independently testable L3 factors (the Mendoza/Harper defect). Confidence-based and
        // LLM-complete early exits are therefore honored only after Level 3 has been processed on a
        // legal decision run; every other route keeps the standard minimum depth of 2. Circuit
        // breakers (depth ceiling, LLM-call ceiling, evidence-priority, no-progress) are unchanged, so
        // this can never force an unbounded hierarchy — it only defers the SOFT confidence/complete
        // exits by one level so the atomic-factor level can be requested.
        var minimumTerminationDepth=IsLegalDecisionEvaluationRun?3:2;
        var poloxiRequest=new PoloxiSearchRequest(request.TenantId,request.UserId,request.Query,request.MaximumResults,request.CorrelationId){GrantedPermissions=request.GrantedPermissions};
        // Raw first LLM result: fire the PLAIN query at the selected model in parallel — exactly what the
        // user would get from the model's own chat interface, before POLOXI touches anything. Comparison
        // only; fail-soft so a raw-call failure never blocks the POLOXI answer.
        // DISABLED for /legal/personalinjury_decision2 (isolated Wide2 route): the raw comparison baseline
        // is intentionally skipped here to avoid the extra reasoning-tier LLM call. Downstream still awaits
        // this task and assigns an empty LlmRawItems collection, so no other behavior changes.
        var llmRawTask=Task.FromResult<IReadOnlyCollection<WideInterpretiveResultItemDto>>([]);
        try
        {
            // Stage 0 (V2.1): Query Contract — separate hard constraints, output requirements, and the
            // ambiguous concepts that actually need disambiguation. Fail-soft: a null contract degrades
            // to the V2 behavior of branching the whole query.
            WideQueryContract? queryContract=null;
            if(configuration.EnableQueryContract)
            {
                queryContract=await ExtractQueryContractAsync(request,configuration,cancellationToken);
                if(queryContract is not null)llmCalls++;
            }
            // V3.2.3 AnswerKind carry-forward: a clarification continuation inherits the ORIGINAL run's
            // classification. The appended answer text pollutes Stage 0 re-classification (it reads like
            // a single-answer/enumeration fragment), but the task itself is unchanged — the user merely
            // filled a missing parameter. Inheriting keeps budgets and the candidate competition keyed
            // to the task that actually asked the question.
            if(!string.IsNullOrWhiteSpace(request.ClarificationAnswer)&&NormalizeAnswerKind(configuration,request.OriginalAnswerKind)is{Length:>0}inheritedKind)
                queryContract=queryContract is null?new(null,null,null,null,[],[],[]){AnswerKind=inheritedKind}:queryContract with{AnswerKind=inheritedKind};
            queryContract=RefineQueryContractForAmbiguity(configuration,queryContract,request.Query);
            // R3 Decision-ownership guard (LEGAL only): on an EVALUATE run the supplied CurrentOutcome is a
            // recorded Matter ASSERTION, not a verified ruling, so it must never be promoted into a FIXED
            // hard constraint that pre-decides the answer. Strip any hard constraint that merely restates the
            // supplied CurrentOutcome; the value still travels to the prompts as a [SUPPLIED] matter field and
            // competes as one candidate outcome. On an IMPLEMENT_DRAFT run the disposition is the governing
            // premise, so constraints are preserved unchanged.
            queryContract=ApplyDecisionOwnershipGuard(queryContract);
            // Clarification disabled globally: the Stage-0 answer-kind classifier can still route a broad
            // query to CLARIFICATION_REQUIRED (which skips candidate competition and returns no ranking).
            // When the gate is off we downgrade that classification so the full ranking pipeline runs and
            // POLOXI returns the best available answer instead of asking. Same config switch, both paths.
            if(!configuration.EnableClarificationGate)
                queryContract=DowngradeClarificationContract(configuration,queryContract);
            var contractClarificationQuestion=queryContract?.RequiresClarification==true?queryContract.ClarificationQuestion:null;
            var contractClarificationTarget=queryContract?.RequiresClarification==true?queryContract.ClarificationTarget:null;
            IReadOnlyCollection<string> contractClarificationOptions=queryContract?.RequiresClarification==true?queryContract.ClarificationOptions:[];
            IReadOnlyCollection<WideClarificationOptionDto> contractClarificationOptionItems=queryContract?.RequiresClarification==true
                ?queryContract.ClarificationOptions.Select((option,index)=>new WideClarificationOptionDto($"OPTION_{index+1}",option,option)).Append(new("OTHER","Something else",null)).ToArray()
                :[];
            // V3.2 Answer-Kind-Aware Workflow Routing: the Stage 0 AnswerKind classification tunes
            // (never forks) the pipeline budgets. CONTENT_ENUMERATION and SINGLE_ANSWER queries do not
            // benefit from deep entity discrimination, so their depth ceiling and information-round
            // caps shrink. Unknown/null kinds always keep the full budgets (fail-safe toward
            // thoroughness, never toward speed). The governing kind is persisted for audit.
            // V3.2.2/V3.2.3 clarification-continuation guard: when the original kind was carried forward
            // the budgets flow naturally from the inherited classification; when an old client omits
            // OriginalAnswerKind, fail safe toward thoroughness — full budgets, never shrunk by a
            // re-classification of the answer-polluted text.
            var isClarificationContinuation=!string.IsNullOrWhiteSpace(request.ClarificationAnswer);
            var(effectiveDepthCeiling,effectiveInformationRounds,answerKindRoutingApplied)=!isClarificationContinuation||NormalizeAnswerKind(configuration,request.OriginalAnswerKind)is{Length:>0}
                ?ResolveAnswerKindBudgets(configuration,queryContract)
                :(configuration.AbsoluteDepthCeiling,configuration.MaximumInformationRounds,false);
            if(queryContract?.AnswerKind is{Length:>0}answerKindCode)
                try{await wideRepository.UpdateWideExecutionAnswerKindAsync(request.TenantId,request.UserId,executionId,answerKindCode,cancellationToken);}catch{/* diagnostics only; never blocks the answer */}
            // Batch-inference overlap: the candidate-seed enumeration depends only on the query and the
            // FINALIZED query contract (both fixed at this point), so its LLM call is started here and
            // awaited where seeds are consumed (before the information rounds). Same guard, same prompt
            // inputs, same fail-soft semantics as the previous inline call — only the timing overlaps
            // Stage 1 intent, hierarchy narrowing, and grounding. Same accepted pattern as llmRawTask.
            var candidateSeedTask=configuration.EnableInformationValue?EnumerateCandidateSeedsAsync(request,configuration,queryContract,cancellationToken):null;

            // V3.20 Legal authority proposal overlap: like the candidate-seed enumeration, this depends only
            // on the query and finalized contract, so its one fail-soft LLM call is started here and awaited
            // just before external grounding. It proposes primary authorities to feed retrieval as LEADS for
            // legal branches that name no citation; every proposed authority still passes the unchanged
            // identity/support admission gates. Legal context + flag gated; null otherwise.
            var legalAuthorityProposalTask=configuration.EnableLegalAuthorityProposal
                &&string.Equals(request.ContextCode?.Trim(),WideSearchContexts.Legal,StringComparison.OrdinalIgnoreCase)
                ?ProposeLegalAuthoritiesAsync(request,configuration,queryContract,cancellationToken):null;

            // Stage 1: Ambiguous intent framing -> problem-specific Level-1 hierarchy (open, not catalog-limited).
            // Use Domain Pack mode: the Level-1 axes are the DB-backed pack Dimensions, so the intent LLM call
            // is skipped and L1 is materialized deterministically from the pack. Off-path is unchanged.
            var useDomainPackHierarchy=_useDomainPack&&_resolvedDomainPackId is not null&&_packDimensions.Count>0;
            // Use Domain Pack mode: L1 (Dimensions) and L2 (Concepts/EvidenceTypes) are deterministic DB
            // rows, so an answer-kind depth budget of 2 would terminate before Option 5 batches a single
            // configured L2 into L3 propositions (observed: CONTENT_ENUMERATION -> ANSWER_KIND_DEPTH_BUDGET
            // at depth 2, zero L3). Guarantee the L2->L3 stage runs; the absolute ceiling still applies.
            if(useDomainPackHierarchy&&effectiveDepthCeiling<3&&configuration.AbsoluteDepthCeiling>=3)
            {
                logger.LogInformation("Wide2 Domain Pack mode: raising effective depth ceiling from {Previous} to 3 so configured L2 parents reach Option 5 L3 generation.",effectiveDepthCeiling);
                effectiveDepthCeiling=3;
            }
            // 0445 Domain Pack automatic-deepening ceiling (DB dial Intelligence.SearchWide.DomainPackDepthCeiling).
            // Bounds ONLY this serial loop (L1 Dimensions -> L2 catalog targets -> L3 atomic propositions) in Domain
            // Pack mode; reaching it records DEPTH_CEILING_REACHED (same circuit-breaker path, never "resolved").
            // Off-path hierarchies, already-persisted deeper nodes, evidence propagation and explicitly targeted
            // deepening are untouched. 0 = no Domain Pack ceiling (AbsoluteDepthCeiling applies).
            if(useDomainPackHierarchy&&configuration.DomainPackDepthCeiling>0&&effectiveDepthCeiling>configuration.DomainPackDepthCeiling)
            {
                logger.LogInformation("Wide2 Domain Pack mode: capping automatic deepening at depth {Ceiling} (was {Previous}); deeper nodes, propagation and targeted deepening are unaffected.",configuration.DomainPackDepthCeiling,effectiveDepthCeiling);
                effectiveDepthCeiling=Math.Max(3,configuration.DomainPackDepthCeiling);
                answerKindRoutingApplied=false;
            }
            if(_useDomainPack&&!useDomainPackHierarchy)
                logger.LogWarning("Wide2 Domain Pack mode is ON but the deterministic hierarchy gate FAILED (resolvedPackId={ResolvedPackId}, packDimensions={DimensionCount}); L1 falls back to the LLM intent proposal, which may consolidate dimensions.",_resolvedDomainPackId?.ToString()??"(null)",_packDimensions.Count);
            IReadOnlyCollection<WideProposedBranch> level1Branches;
            if(useDomainPackHierarchy)
            {
                level1Branches=BuildDomainPackLevel1Branches();
            }
            else
            {
                var intent=await ProposeIntentAsync(request,capabilities,configuration,queryContract,cancellationToken);
                llmCalls++;
                level1Branches=intent.Branches;
            }
            var currentLevel=MaterializeBranches(level1Branches,executionId,request.TenantId,1,new Dictionary<string,WideBranchRecord>(),configuration,deterministic:useDomainPackHierarchy);
            await wideRepository.SaveWideBranchesAsync(currentLevel,request.UserId,cancellationToken);
            foreach(var branch in currentLevel)_persistedBranchIds.Add(branch.WideBranchId);
            allBranches.AddRange(currentLevel);

            // Real-time cockpit feed: the Level-1 hierarchy is now framed. Surface the count of top-level
            // outcomes/interpretations and the factors identified so far as provisional counters.
            _progressCompetingOutcomes=currentLevel.Count(branch=>!branch.IsEliminated);
            _progressIdentifiedFactors=allBranches.Count;
            await PublishProgressAsync("HIERARCHY","Analyzing…",true,"Framing candidate outcomes",cancellationToken);

            // Stage 2: iterative loop — ground, eliminate, check confidence, then propose the next narrower level.
            while(currentLevel.Length>0)
            {
                depth++;
                var survivors=new List<WideBranchRecord>();
                // Bounded parallel grounding: branches within a level are independent (they only read the
                // previous level's evidence keys), so retrieval waits overlap. Results are merged
                // sequentially in branch order so evidence, keys, and audit output stay deterministic.
                var groundingResults=new (string StatusCode,IReadOnlyCollection<PoloxiEvidenceDto> Evidence,HashSet<string> Keys)[currentLevel.Length];
                // LATENCY: the DB-backed Domain Pack catalog scaffolding (L1 DIM_ and L2 CPT_/EVD_ nodes) is
                // deterministic structure, not a retrievable proposition - grounding it issued one retrieval
                // round-trip per node every run for zero answer value. Only the atomic L3+ propositions carry
                // matter/evidence claims worth grounding. Structural nodes get a synthetic non-grounded result
                // (no IO, empty evidence, "STRUCTURAL" status) so they remain in the hierarchy without the
                // evidence-void DORMANT demotion that "GROUNDED"+no-evidence would trigger below.
                static bool IsDomainPackStructuralNode(WideBranchRecord branch)=>
                    branch.BranchCode.StartsWith("DIM_",StringComparison.OrdinalIgnoreCase)
                    ||branch.BranchCode.StartsWith("CPT_",StringComparison.OrdinalIgnoreCase)
                    ||branch.BranchCode.StartsWith("EVD_",StringComparison.OrdinalIgnoreCase);
                using(var groundingGate=new SemaphoreSlim(Math.Max(1,configuration.GroundingConcurrency)))
                    await Task.WhenAll(currentLevel.Select(async(branch,index)=>
                    {
                        if(useDomainPackHierarchy&&IsDomainPackStructuralNode(branch))
                        {
                            groundingResults[index]=("STRUCTURAL",[],new HashSet<string>(branchEvidenceKeys.GetValueOrDefault(branch.WideBranchId)??[]));
                            return;
                        }
                        await groundingGate.WaitAsync(cancellationToken);
                        try{groundingResults[index]=await GroundBranchAsync(branch,poloxiRequest,capabilities,request.MaximumResults,branchEvidenceKeys,cancellationToken);}
                        finally{groundingGate.Release();}
                    }));
                var levelOutcomes=new List<WideBranchOutcomeUpdate>(currentLevel.Length);
                for(var index=0;index<currentLevel.Length;index++)
                {
                    var branch=currentLevel[index];
                    var grounded=groundingResults[index];
                    branchEvidenceKeys[branch.WideBranchId]=grounded.Keys;
                    evidence.AddRange(grounded.Evidence);
                    // Deterministic Domain Pack scaffolding is never grounded (status STRUCTURAL): it always stays
                    // ACTIVE so it keeps narrowing into its DB-backed children (DIM_->CPT_/EVD_->L3). It must not
                    // be demoted by an interpretation-prior threshold or the evidence-void rule - it carries no
                    // evidence claim of its own; the atomic L3 propositions beneath it do.
                    if(useDomainPackHierarchy&&grounded.StatusCode=="STRUCTURAL")
                    {
                        var structural=branch with{GroundingStatusCode=grounded.StatusCode,EvidenceCount=0,IsEliminated=false,EliminationReason=null,BranchStateCode=WideBranchStates.Active,InterpretationPrior=branch.Confidence};
                        levelOutcomes.Add(new(structural.WideBranchId,structural.GroundingStatusCode,0,false,null));
                        allBranches[allBranches.FindIndex(item=>item.WideBranchId==branch.WideBranchId)]=structural;
                        survivors.Add(structural);
                        continue;
                    }
                    // V2.1 branch lifecycle: the LLM percentage is an Interpretation Prior controlling retrieval
                    // allocation, NOT truth. Low priors demote to SECONDARY/DORMANT instead of eliminating.
                    // PRUNED is reserved for hard-constraint violations, explicit contradictions, or
                    // structurally invalid branches — NEVER for merely lacking enterprise evidence, because
                    // Wide search is knowledge-oriented and many valid branches are interpretive-only.
                    var state=branch.Confidence>=configuration.SecondaryBranchThreshold?WideBranchStates.Active
                        :branch.Confidence>=configuration.DormantBranchThreshold?WideBranchStates.Secondary
                        :WideBranchStates.Dormant;
                    string? eliminationReason=null;
                    if(grounded.StatusCode=="GROUNDED"&&grounded.Evidence.Count==0&&branch.Confidence<configuration.TargetConfidence)
                    {
                        // Evidence-void grounding demotes to DORMANT: the branch stays in the answer path with
                        // a reduced footprint and can be reactivated by the V2.1 reweight if external evidence
                        // supports it. It is not pruned — absence of enterprise evidence is not a contradiction.
                        state=WideBranchStates.Dormant;
                        eliminationReason="Grounded capability search returned no enterprise evidence: dormant, reactivatable if evidence supports it.";
                    }
                    else if(state==WideBranchStates.Secondary)eliminationReason=$"Interpretation prior {branch.Confidence:P0} below {configuration.SecondaryBranchThreshold:P0}: reduced retrieval budget, not eliminated.";
                    else if(state==WideBranchStates.Dormant)eliminationReason=$"Interpretation prior {branch.Confidence:P0} below {configuration.DormantBranchThreshold:P0}: dormant, reactivatable if evidence supports it.";
                    var eliminated=state==WideBranchStates.Pruned;
                    var updated=branch with{GroundingStatusCode=grounded.StatusCode,EvidenceCount=grounded.Evidence.Count,IsEliminated=eliminated,EliminationReason=eliminationReason,BranchStateCode=state,InterpretationPrior=branch.Confidence};
                    levelOutcomes.Add(new(updated.WideBranchId,updated.GroundingStatusCode,updated.EvidenceCount,updated.IsEliminated,updated.EliminationReason));
                    allBranches[allBranches.FindIndex(item=>item.WideBranchId==branch.WideBranchId)]=updated;
                    // ACTIVE and SECONDARY branches keep narrowing; DORMANT branches stay in the answer path
                    // with a smaller footprint but do not spawn deeper levels; PRUNED branches stop entirely.
                    if(state is WideBranchStates.Active or WideBranchStates.Secondary)survivors.Add(updated);
                }
                // One round trip persists the whole level's grounding outcomes (same audit data as before).
                await wideRepository.UpdateWideBranchOutcomesAsync(request.TenantId,levelOutcomes,cancellationToken);
                if(survivors.Count==0)
                {
                    // V2.3 termination-code fix: NO_SURVIVORS is reserved for the case where NOTHING remains
                    // in the answer path (everything pruned). When only this level's branches went DORMANT,
                    // earlier levels and dormant branches still participate in the answer — that is a settled
                    // hierarchy, not an empty one.
                    terminationReason=allBranches.Any(branch=>!branch.IsEliminated)?"HIERARCHY_SETTLED":"NO_SURVIVORS";
                    break;
                }

                // Confidence: evidence-weighted aggregate over surviving paths.
                // Minimum depth (2 normally, 3 for legal decision runs): confidence/LLM-complete exits
                // are honored only after that level has been processed, so shallow hierarchies cannot
                // terminate before the atomic-factor level is generated.
                aggregateConfidence=ComputeAggregateConfidence(survivors);
                if(depth>=minimumTerminationDepth&&aggregateConfidence>=configuration.TargetConfidence){terminationReason="CONFIDENCE_REACHED";break;}

                // Natural LLM termination: no surviving branch wants further narrowing.
                if(depth>=minimumTerminationDepth&&survivors.All(branch=>!branch.ContinueNarrowing)){terminationReason="LLM_COMPLETE";break;}

                // Circuit breakers (never functional limits; audited when reached).
                if(depth>=effectiveDepthCeiling){terminationReason=answerKindRoutingApplied&&effectiveDepthCeiling<configuration.AbsoluteDepthCeiling?"ANSWER_KIND_DEPTH_BUDGET":"DEPTH_CEILING_REACHED";break;}
                if(llmCalls+2>configuration.MaximumTotalLlmCalls){terminationReason="LLM_CALL_CEILING_REACHED";break;}

                // V2.3 evidence-priority expansion guard: when the hierarchy is already deep but most
                // surviving branches still lack ANY evidence, the weakness is evidence coverage, not
                // semantic understanding — stop generating deeper branches and let the V2.2 information
                // rounds investigate what was already discovered instead.
                if(depth>=configuration.EvidencePriorityMinimumDepth)
                {
                    var supportedShare=survivors.Count==0?0m:(decimal)survivors.Count(branch=>branch.EvidenceCount>0)/survivors.Count;
                    if(supportedShare<configuration.EvidencePriorityCoverageFloor){terminationReason="EVIDENCE_COVERAGE_PRIORITY";break;}
                }

                // WIDE_HIERARCHY_STEP RETIREMENT: the retired prompt is no longer invoked. The hierarchy keeps
                // its DB-backed L1 (DIM_) and L2 (CPT_/EVD_) levels, and the L3 atomic propositions are still
                // generated UNDER each DB-backed L2 parent (GenerateDomainPackLevel3Async -> ProposeBatchAsync),
                // but that generation now runs on the atomic-contract WIDE_INTENT prompt (0470 v4.0) instead of
                // WIDE_HIERARCHY_STEP. The off-path (non-Domain-Pack) hierarchy is bounded to its DB levels.
                if(!useDomainPackHierarchy){terminationReason="HIERARCHY_SETTLED";break;}

                // Progressive narrowing: propose the next level from surviving branches AND their grounding outcomes.
                // When forcing the minimum depth of 2, narrow all survivors even if none opted to continue.
                var narrowingParents=survivors.Where(branch=>branch.ContinueNarrowing).ToArray();
                if(narrowingParents.Length==0)narrowingParents=survivors.ToArray();
                // Symmetric-depth enforcement: until the run reaches its minimum termination depth, EVERY
                // surviving branch must be decomposed one more level — not only the ones the LLM flagged
                // ContinueNarrowing. Otherwise the model typically marks just the first L1 subtree to
                // continue and treats the later L1 siblings' children as terminal, producing the
                // "only the first L1 generated L3s; the other L1s stopped at L2" asymmetry. Forcing all
                // survivors here keeps L2->L3 (and every pre-minimum level) balanced across siblings.
                if(depth<minimumTerminationDepth)narrowingParents=survivors.ToArray();
                var parentsByCode=survivors.ToDictionary(branch=>branch.BranchCode,StringComparer.OrdinalIgnoreCase);
                WideBranchRecord[] nextLevel;
                // Use Domain Pack mode: Level-2 is the DB-backed Concepts + EvidenceTypes (siblings) under each
                // surviving Dimension parent, so the next-level LLM call is skipped for depth 1->2 only. L3+ is
                // still LLM-generated via ProposeNextLevelAsync below. Off-path is unchanged.
                if(useDomainPackHierarchy&&depth==1)
                {
                    await BuildMatterEvidencePresenceSignalsAsync(request,evidence,cancellationToken);
                    var packLevel2=narrowingParents
                        .Where(parent=>parent.BranchCode.StartsWith("DIM_",StringComparison.OrdinalIgnoreCase))
                        .SelectMany(parent=>BuildDomainPackLevel2Branches(parent.BranchCode["DIM_".Length..]))
                        .ToArray();
                    nextLevel=MaterializeBranches(packLevel2,executionId,request.TenantId,depth+1,parentsByCode,configuration,deterministic:true);
                    // Option 5 scope ledger rows (one per configured L2 target) are persisted AFTER
                    // SaveWideBranchesAsync below: Legal_WideBranchScope.WideBranchId is an FK to Legal_WideBranch.
                }
                else if(useDomainPackHierarchy&&depth==2)
                {
                    // Option 5: complete-coverage adaptive batching. Every in-scope L2 parent is assigned to a
                    // budget-sized batch (shared dimension context, bounded parent lines + reused passages);
                    // returned coverage is validated in code against the assignment; thin/missing parents get
                    // one targeted retry; outcomes are persisted per parent. Option 6 (optional, DB switch)
                    // only re-orders: a priority tier is processed first in smaller batches, never excluded.
                    // Complete-coverage invariant: the L3 parent set is the materialized in-scope L2 catalog
                    // (every CPT_/EVD_ branch at this level that was not pruned), NOT the lifecycle survivors.
                    // Branch state (ACTIVE/SECONDARY/DORMANT) is an ordering/audit signal only; it must never
                    // gate whether a configured Domain Pack factor receives its L3 model pass.
                    var packParents=allBranches
                        .Where(branch=>branch.LevelNumber==depth&&!branch.IsEliminated&&(branch.BranchCode.StartsWith("CPT_",StringComparison.OrdinalIgnoreCase)||branch.BranchCode.StartsWith("EVD_",StringComparison.OrdinalIgnoreCase)))
                        .ToArray();
                    if(packParents.Length>narrowingParents.Length)logger.LogInformation("Wide2 Domain Pack L3: {Reinstated} in-scope L2 parent(s) below the survivor thresholds were reinstated so the L3 pass covers the full materialized catalog.",packParents.Length-narrowingParents.Length);
                    var packParentsByCode=packParents.ToDictionary(branch=>branch.BranchCode,StringComparer.OrdinalIgnoreCase);
                    var coverage=await GenerateDomainPackLevel3Async(request,executionId,packParents,allBranches,packParentsByCode,capabilities,configuration,depth+1,evidence,queryContract,llmCalls,cancellationToken);
                    llmCalls=coverage.LlmCalls;
                    nextLevel=coverage.Children;
                    if(coverage.UnprocessedParents>0)l3CoverageIncomplete=true;
                }
                else
                {
                    var batches=BuildHierarchyParentBatches(narrowingParents,allBranches);
                    // Pre-slice to the batches the LLM-call ceiling allows BEFORE dispatch. Each batch is one
                    // ProposeNextLevelAsync call; at least one batch always runs (the previous sequential loop
                    // also ran the first batch unconditionally via its Count>0 guard). This replaces the
                    // mid-loop break so the surviving budget is deterministic regardless of dispatch order.
                    var allowedBatchCount=batches.Count==0?0:Math.Max(1,Math.Min(batches.Count,configuration.MaximumTotalLlmCalls-llmCalls));
                    var plannedBatches=batches.Take(allowedBatchCount).ToArray();
                    // Within a single depth level the parent batches are disjoint and independent, so their
                    // decomposition calls run concurrently under a bounded gate. Results are captured per batch
                    // index and materialized in ORIGINAL batch order so the downstream cross-level/intra-level
                    // dedup (currentCodes + GroupBy.First) is byte-for-byte identical to the sequential path.
                    var batchedChildren=new List<WideBranchRecord>();
                    if(plannedBatches.Length>0)
                    {
                        var proposalsByIndex=new WideLevelProposal?[plannedBatches.Length];
                        using(var proposalGate=new SemaphoreSlim(Math.Max(1,configuration.HierarchyProposalConcurrency)))
                            await Task.WhenAll(plannedBatches.Select(async(batch,index)=>
                            {
                                await proposalGate.WaitAsync(cancellationToken);
                                try{proposalsByIndex[index]=await ProposeNextLevelAsync(request,batch,capabilities,configuration,depth+1,evidence,queryContract,cancellationToken);}
                                finally{proposalGate.Release();}
                            }));
                        for(var index=0;index<proposalsByIndex.Length;index++)
                        {
                            llmCalls++;
                            if(proposalsByIndex[index] is{}proposal)
                                batchedChildren.AddRange(MaterializeBranches(proposal.Branches,executionId,request.TenantId,depth+1,parentsByCode,configuration));
                        }
                    }
                    nextLevel=batchedChildren.ToArray();
                }
                // Degenerate-progress guard
                // immediately-preceding level's codes is not enough: the model can re-emit a code that
                // already exists at a NON-adjacent earlier level (e.g. "WAGE_LOSS_CLAIMED" generated at L1
                // reappearing at L3). Because survivors accumulate across ALL levels, such a cross-level
                // duplicate later collides in the information-value round's eligible.ToDictionary(BranchCode).
                // Guard against EVERY code already materialized in the hierarchy so codes stay globally unique.
                var currentCodes=allBranches.Select(branch=>branch.BranchCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
                nextLevel=nextLevel.Where(branch=>!currentCodes.Contains(branch.BranchCode)).ToArray();
                // Intra-level BranchCode dedup: now that every surviving parent is decomposed in a single
                // hierarchy-step call, the model can emit the SAME child branchCode under two different
                // parents (e.g. a shared "FULL_VALUE_SETTLEMENT_CANDIDATE" outcome). Duplicate codes at one
                // level later break dictionary-keyed lookups (survivors/eligible ToDictionary by BranchCode).
                // Keep the first occurrence of each code so codes stay unique per level while every parent
                // still deepens. Uncovered parents are then backfilled by the sibling-coverage pass below.
                nextLevel=nextLevel
                    .GroupBy(branch=>branch.BranchCode,StringComparer.OrdinalIgnoreCase)
                    .Select(group=>group.First())
                    .ToArray();
                if(nextLevel.Length==0)
                {
                    // Degenerate next level. On a legal-decision run that has NOT yet reached the minimum
                    // atomic-factor depth, a rephrased proposal usually means the model treated the broad L1
                    // dispositions/dimensions as terminal instead of decomposing them. Rather than stopping at
                    // depth 1 (the "only L1" defect), retry ONCE with an explicit atomic-decomposition
                    // directive so migration 0324's atomic-factor rule is enforced deterministically. The
                    // LLM-call ceiling still bounds this; a second degenerate result concedes NO_PROGRESS.
                    if(IsLegalDecisionEvaluationRun&&depth<minimumTerminationDepth&&llmCalls+2<=configuration.MaximumTotalLlmCalls)
                    {
                        const string atomicDirective="ATOMIC DECOMPOSITION REQUIRED: The parent branches above are broad evaluation dimensions or disposition outcomes, NOT atomic factors. Do NOT rephrase or restate them. For EACH parent, decompose it into its atomic, independently testable child propositions (the distinct legal elements, burden components, factual predicates, or evidentiary sub-issues that must each be established for that parent). Every child must have a NEW distinct branchCode, a narrower proposition than its parent, and continueNarrowing set appropriately. Return only genuinely narrower atomic children.";
                        var retryProposal=await ProposeNextLevelAsync(request,narrowingParents,capabilities,configuration,depth+1,evidence,queryContract,cancellationToken,atomicDirective);
                        llmCalls++;
                        nextLevel=MaterializeBranches(retryProposal.Branches,executionId,request.TenantId,depth+1,parentsByCode,configuration)
                            .Where(branch=>!currentCodes.Contains(branch.BranchCode)).ToArray()
                            .GroupBy(branch=>branch.BranchCode,StringComparer.OrdinalIgnoreCase)
                            .Select(group=>group.First())
                            .ToArray();
                    }
                    if(nextLevel.Length==0){terminationReason="NO_PROGRESS";break;}
                }
                // Sibling-coverage completion: a single hierarchy-step call that must decompose several
                // surviving parents at once frequently deepens only the first parent(s) and returns no
                // children for later siblings. That is exactly the "only the first L1 produced L3s; the
                // other L1s stopped at L2" defect, and it also leaves the reasoning hierarchy asymmetric.
                // Detect every narrowing parent that received zero children at this level and decompose it
                // with a focused, single-parent call so all branches deepen symmetrically. Each focused
                // child is force-attached to its parent. Bounded by the same LLM-call ceiling.
                var coveredParentIds=nextLevel.Where(child=>child.ParentWideBranchId is not null).Select(child=>child.ParentWideBranchId!.Value).ToHashSet();
                // Option 5: a parent the batch pass explicitly explained (INFORMATION_GAP / NOT_APPLICABLE /
                // retried THIN_RESULT) is covered by its processing-ledger row; re-calling it would reintroduce
                // the per-parent cost the batching removed and could not add evidence that does not exist.
                var uncoveredParents=narrowingParents.Where(parent=>!coveredParentIds.Contains(parent.WideBranchId)&&!_explainedParentIds.Contains(parent.WideBranchId)).ToArray();
                if(uncoveredParents.Length>0)
                {
                    const string siblingCoverageDirective="SIBLING DECOMPOSITION REQUIRED: Decompose ONLY the single parent branch listed above into its atomic, independently testable child propositions (its distinct legal elements, burden components, factual predicates, or evidentiary sub-issues). Every child must have a NEW distinct branchCode, a narrower proposition than the parent, and its parentBranchCode set to that parent. Do not restate the parent and do not introduce children for any other branch.";
                    var completionChildren=new List<WideBranchRecord>();
                    var producedCodes=nextLevel.Select(child=>child.BranchCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach(var parent in uncoveredParents)
                    {
                        if(llmCalls+2>configuration.MaximumTotalLlmCalls)break;
                        var singleParent=new[]{parent};
                        var singleParentByCode=singleParent.ToDictionary(item=>item.BranchCode,StringComparer.OrdinalIgnoreCase);
                        var focusedProposal=await ProposeNextLevelAsync(request,singleParent,capabilities,configuration,depth+1,evidence,queryContract,cancellationToken,siblingCoverageDirective);
                        llmCalls++;
                        var focusedChildren=MaterializeBranches(focusedProposal.Branches,executionId,request.TenantId,depth+1,singleParentByCode,configuration)
                            .Where(child=>!currentCodes.Contains(child.BranchCode)&&producedCodes.Add(child.BranchCode))
                            .Select(child=>child with{ParentWideBranchId=parent.WideBranchId})
                            .ToArray();
                        completionChildren.AddRange(focusedChildren);
                    }
                    if(completionChildren.Count>0)nextLevel=nextLevel.Concat(completionChildren).ToArray();
                }
                // Parent-resolution guard (applied AFTER sibling coverage so it never starves depth): a child
                // whose parentBranchCode matched no surviving parent would persist as a root at Depth>1 and fail
                // the hierarchy-execution consistency validator. Drop only those; never empty a non-empty level.
                var attachedChildren=nextLevel.Where(branch=>branch.ParentWideBranchId is not null).ToArray();
                if(attachedChildren.Length>0&&attachedChildren.Length<nextLevel.Length)
                {
                    logger.LogInformation("Wide2 level {Level}: dropped {Dropped} proposed branch(es) with unresolved parent codes.",depth+1,nextLevel.Length-attachedChildren.Length);
                    nextLevel=attachedChildren;
                }
                // 0442 per-matter Atomic Propositions (HIGH IMPACT gate): persist every accepted L3+ proposition with
                // its parent L2 target, worker and call provenance; persisted OUT_OF_SCOPE rows (USER authoritative)
                // are marked eliminated for this run (MATTER_SCOPE_OUT) - never removed. Fail-soft.
                if(useDomainPackHierarchy&&depth>=2)nextLevel=await PersistMatterAtomicPropositionsAsync(request,executionId,nextLevel,allBranches,configuration,depth+1,cancellationToken);
                await wideRepository.SaveWideBranchesAsync(nextLevel,request.UserId,cancellationToken);
                foreach(var branch in nextLevel)_persistedBranchIds.Add(branch.WideBranchId);
                // Option 5 scope ledger: one durable row per configured L2 target (in-scope rows get their
                // materialized branch id; rule-excluded rows keep a null branch id). Fail-soft.
                if(useDomainPackHierarchy&&depth==1)await PersistScopeLedgerAsync(request,executionId,nextLevel,cancellationToken);
                await PersistLevelProvenanceAsync(request,nextLevel,cancellationToken);
                allBranches.AddRange(nextLevel);
                currentLevel=nextLevel;

                // Real-time cockpit feed: a narrower level was generated and grounded. Update the running
                // factor count and admitted-evidence count so the console auto-increments while processing.
                // Count DISTINCT admitted evidence (by entity identity) rather than per-branch occurrences:
                // the same corpus passage/entity grounds under many branches/levels, so evidence.Count sums
                // occurrences and inflates the cockpit chip. Deduping keeps the live value consistent with the
                // final EnterpriseEvidenceCount reconciliation.
                _progressIdentifiedFactors=allBranches.Count;
                _progressAdmittedEvidence=DistinctAdmittedEvidenceCount(evidence);
                // Surface the actual factor name(s) just decomposed so users see the pipeline is pulling
                // real content, not a generic spinner. Show the first new branch label, with a "+N more"
                // suffix when several were produced at this level.
                var newFactorNames=nextLevel.Select(b=>b.DisplayName?.Trim()).Where(name=>!string.IsNullOrWhiteSpace(name)).ToArray();
                string narrowingMessage;
                if(newFactorNames.Length==0)
                {
                    narrowingMessage=$"Decomposing factors (level {depth})";
                }
                else if(newFactorNames.Length==1)
                {
                    narrowingMessage=newFactorNames[0]!;
                }
                else
                {
                    narrowingMessage=$"{newFactorNames[0]} (+{newFactorNames.Length-1} more)";
                }
                await PublishProgressAsync("NARROWING","Analyzing…",true,narrowingMessage,cancellationToken);
            }

            // Rank deduplicated evidence across surviving grounded paths only — evidence collected for
            // branches that were later eliminated must not surface as authorized evidence.
            MarkPhase("EVIDENCE_RANKING");
            var survivingBranchIds=allBranches.Where(branch=>!branch.IsEliminated).Select(branch=>branch.WideBranchId).ToHashSet();
            var survivingEvidence=evidence.Where(item=>survivingBranchIds.Contains(item.HierarchyBranchId)).ToList();
            var ranked=RankEvidence(survivingEvidence,poloxiRequest,new(false,1,configuration.MinimumBranchConfidence,configuration.MaximumBranchesPerLevel*Math.Max(depth,1),request.MaximumResults,false));

            // Stage 3: verified answer composed from surviving paths + enterprise evidence.
            var survivorsFinal=allBranches.Where(branch=>!branch.IsEliminated).ToArray();
            if(aggregateConfidence==0m&&survivorsFinal.Length>0)aggregateConfidence=ComputeAggregateConfidence(survivorsFinal);
            // Live external grounding (fail-soft): retrieve fresh web snippets for interpretive paths so
            // time-sensitive figures come from current sources instead of stale model memory.
            // V3.4 evidence reuse: a verified continuation first inherits the parent execution's
            // persisted evidence pool - the original run already grounded the base query, so the
            // continuation only needs the clarification-driven delta. Reused and fresh snippets are
            // URL-deduplicated (fresh wins) so the pool never double-counts a source.
            // V3.20: await the overlapped legal authority proposal (fail-soft; empty when disabled or on
            // failure) and pass the proposed authorities into grounding as retrieval LEADS. They only widen
            // retrieval coverage for legal branches that name no citation; the admission gates are unchanged.
            IReadOnlyList<ProposedLegalAuthority> proposedLegalAuthorities=legalAuthorityProposalTask is null?[]:await legalAuthorityProposalTask;
            var proposedAuthorityLeads=proposedLegalAuthorities.Select(item=>item.Reference).ToArray();
            var externalKnowledge=await GatherExternalKnowledgeAsync(request,executionId,survivorsFinal.Where(branch=>branch.GroundingStatusCode=="INTERPRETIVE").ToArray(),configuration.ExternalRetrievalConcurrency,proposedAuthorityLeads,configuration.ExternalGroundingBudgetSeconds,cancellationToken);
            if(continuationState is not null)
            {
                try
                {
                    var inherited=await wideRepository.GetExecutionExternalKnowledgeAsync(request.TenantId,continuationState.WideExecutionId,cancellationToken);
                    if(inherited.Count>0)
                    {
                        var freshUrls=externalKnowledge.Select(snippet=>snippet.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        externalKnowledge=externalKnowledge.Concat(inherited.Where(snippet=>!freshUrls.Contains(snippet.Url))).ToArray();
                    }
                }
                catch(Exception)when(!cancellationToken.IsCancellationRequested){/* reuse is an optimization; never blocks the run */}
            }
            // ── Matter-corpus evidence merge (fail-soft) ─────────────────────────────────────────────
            // Wide2 already grounds the Matter Context Snapshot as enterprise evidence, but the uploaded-
            // document evidence graph (verified fact-propositions surfaced in the Evidence tab) lives in a
            // SEPARATE data plane and never reached scoring. Project those propositions into attributed
            // snippets and merge them so BOTH sources vote through the SAME scoring chain below. URL de-dup
            // prevents double-counting an authority already present in the external pool. Matter-scoped only.
            // Document-backed corpus evidence (carrying real LegalDocumentVersionId) captured so the
            // Factor Inventory can attach clickable PDF reference chips, not only matter-fact chips.
            IReadOnlyList<PoloxiEvidenceDto> corpusDocumentEvidence=[];
            if(request.MatterId is {} corpusMatterId)
            {
                try
                {
                    var evidenceGraph=await documentCorpusRepository.GetMatterEvidenceGraphAsync(request.TenantId,corpusMatterId,cancellationToken);
                    // Capture the loaded graph verbatim so the Deep Citations composer can project the exact
                    // proposition ↔ document-evidence linkage (page/section/quote/dimension/verification) the
                    // Evidence tab renders. Deterministic reuse of this SAME load; no extra round-trip.
                    _matterEvidenceGraph=evidenceGraph;
                    // Optional embedding-based attachment (OFF by default). Null lookup = lexical-only (unchanged behavior).
                    var corpusSemanticLookup=await WideCorpusSemanticAttachment.BuildAsync(aiProviderRouter,logger,request.TenantId,executionId.ToString(),configuration,evidenceGraph,survivorsFinal,cancellationToken);
                    var corpusSemanticThreshold=corpusSemanticLookup is null?1m:configuration.CorpusBranchMinSemanticSimilarity;
                    var corpusSnippets=WideCorpusEvidenceProjection.Project(evidenceGraph,survivorsFinal,DateTime.UtcNow,configuration.CorpusBranchMinOverlap,corpusSemanticLookup,corpusSemanticThreshold);
                    {
                        var existingUrls=externalKnowledge.Select(snippet=>snippet.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        var freshCorpus=corpusSnippets.Where(snippet=>!existingUrls.Contains(snippet.Url)).ToArray();
                        if(freshCorpus.Length>0)
                        {
                            externalKnowledge=externalKnowledge.Concat(freshCorpus).ToArray();
                            logger.LogInformation("LEGAL-TRACE stage=corpus-merge matterId={MatterId} propositions={Propositions} projectedSnippets={Projected} merged={Merged}",corpusMatterId,evidenceGraph.Propositions?.Count??0,corpusSnippets.Count,freshCorpus.Length);
                        }
                    }
                    // Persist admitted document-corpus propositions as branch-attributed evidence rows so the
                    // uploaded-document evidence lands in Legal_WideRunEvidence carrying its REAL document
                    // EvidenceTypeCode. Previously only matter facts (MATTER_FACT/LEGAL_MATTER) were ever
                    // persisted, so an L3 evidence-type query could never reveal the document evidence that
                    // actually drove scoring. Same admission gate; branch evidence counts are updated below.
                    var corpusEvidence=WideCorpusEvidenceProjection.ProjectEvidence(evidenceGraph,survivorsFinal,corpusMatterId,configuration.CorpusBranchMinOverlap,corpusSemanticLookup,corpusSemanticThreshold);
                    if(corpusEvidence.Count>0)
                    {
                        evidence.AddRange(corpusEvidence);
                        corpusDocumentEvidence=corpusEvidence;
                        foreach(var branch in survivorsFinal)
                        {
                            var branchCorpusCount=corpusEvidence.Count(item=>item.HierarchyBranchId==branch.WideBranchId);
                            if(branchCorpusCount>0)
                            {
                                var index=allBranches.FindIndex(item=>item.WideBranchId==branch.WideBranchId);
                                if(index>=0)
                                    allBranches[index]=allBranches[index] with{EvidenceCount=allBranches[index].EvidenceCount+branchCorpusCount};
                            }
                        }
                        survivorsFinal=allBranches.Where(branch=>!branch.IsEliminated).ToArray();
                        logger.LogInformation("LEGAL-TRACE stage=corpus-evidence-persist matterId={MatterId} rows={Rows} branches={Branches} types={Types}",corpusMatterId,corpusEvidence.Count,corpusEvidence.Select(item=>item.HierarchyBranchId).Distinct().Count(),corpusEvidence.Select(item=>item.EntityTypeCode).Distinct().Count());
                    }
                }
                catch(Exception ex)when(!cancellationToken.IsCancellationRequested){logger.LogWarning(ex,"LEGAL-TRACE stage=corpus-merge matterId={MatterId} failed; continuing with external-only evidence",corpusMatterId);}
            }
            // V2.1 three-score model: Interpretation Prior (LLM), Evidence Support (deterministic, from
            // enterprise evidence and matched external snippets), POLOXI Confidence (weighted combination).
            // Matter-fact grounding: Wide2 is knowledge-only, so the enterprise `evidence` pool was always
            // empty and legal decision runs reported "0 enterprise evidence / 2% coverage" even when the
            // matter had a policy, injuries, bills, a demand, and witnesses on file. Project the immutable
            // Matter Context Snapshot into branch-attributed evidence rows so those saved facts count toward
            // EvidenceSupport and coverage. Every (fact → proposition) pair clears the SAME fact-binding gate
            // the Factor Inventory uses, so status enums still cannot establish settlement propositions.
            IReadOnlyList<PoloxiEvidenceDto> matterFactEvidenceAdmitted=[];
            if(_matterContext is not null)
            {
                var matterFactEvidence=BuildMatterFactEvidence(survivorsFinal,_matterContext,_factBindingValidator,_factBindingSemanticProbe);
                if(matterFactEvidence.Count>0)
                {
                    evidence.AddRange(matterFactEvidence);
                    matterFactEvidenceAdmitted=matterFactEvidence;
                    foreach(var branch in survivorsFinal)
                    {
                        var branchMatterCount=matterFactEvidence.Count(item=>item.HierarchyBranchId==branch.WideBranchId);
                        if(branchMatterCount>0)
                        {
                            var index=allBranches.FindIndex(item=>item.WideBranchId==branch.WideBranchId);
                            if(index>=0)
                                allBranches[index]=allBranches[index] with{EvidenceCount=allBranches[index].EvidenceCount+branchMatterCount};
                        }
                    }
                    survivorsFinal=allBranches.Where(branch=>!branch.IsEliminated).ToArray();
                    logger.LogInformation("Wide2 matter-fact grounding for matter {MatterId}: admitted {Count} matter-fact evidence row(s) across {Branches} branch(es).",_matterContext.MatterId,matterFactEvidence.Count,matterFactEvidence.Select(item=>item.HierarchyBranchId).Distinct().Count());
                }
            }
            survivorsFinal=survivorsFinal.Select(branch=>
            {
                var support=ComputeEvidenceSupport(branch,evidence,externalKnowledge,configuration);
                var poloxiConfidence=Math.Clamp(configuration.PriorWeight*branch.Confidence+configuration.EvidenceWeight*support,0,1);
                // V3.19 Reconnect UI/telemetry evidence count with the internal evidence model: the
                // per-branch EvidenceCount was set only from enterprise grounding (0 for INTERPRETIVE
                // branches), so admitted external sources were visible in the UI yet reported as
                // "0 evidence". Fold in the ADMITTED external snippets for this branch (identity-verified,
                // not merely retrieved) so EvidenceCount reflects credited evidence. Retrieved-but-rejected
                // (UNVERIFIED) snippets are excluded, honoring "do not count every retrieved source".
                var admittedExternal=CountAdmittedExternalEvidence(branch,externalKnowledge);
                var evidenceCount=branch.EvidenceCount+admittedExternal;
                // V2.1 REWEIGHT: evidence revises the branch state — a DORMANT branch with strong evidence
                // support is reactivated, and a high-prior branch without support is demoted. PRUNED
                // (constraint violation / evidence-void) is terminal and never reactivated here.
                var state=branch.BranchStateCode==WideBranchStates.Pruned?WideBranchStates.Pruned
                    :poloxiConfidence>=configuration.SecondaryBranchThreshold?WideBranchStates.Active
                    :poloxiConfidence>=configuration.DormantBranchThreshold?WideBranchStates.Secondary
                    :WideBranchStates.Dormant;
                return branch with{InterpretationPrior=branch.Confidence,EvidenceSupport=support,EvidenceCount=evidenceCount,PoloxiConfidence=poloxiConfidence,BranchStateCode=state};
            }).ToArray();
            foreach(var branch in survivorsFinal)
                allBranches[allBranches.FindIndex(item=>item.WideBranchId==branch.WideBranchId)]=branch;

            // V3.19 STAGE 9 (evidence-support rollup): per-branch line that makes the whole
            // retrieved -> matched -> accepted -> count -> support chain copy-pasteable from the log for
            // benchmark reporting. accepted = admitted (identity-verified, non-UNVERIFIED) snippets
            // attributed to the branch; maxRelevance = the strongest admitted snippet relevance;
            // evidenceSupport = the deterministic value that feeds POLOXI confidence.
            foreach(var branch in survivorsFinal)
            {
                var attributedAll=externalKnowledge.Count(snippet=>snippet.BranchId==branch.WideBranchId||(snippet.BranchId is null&&snippet.Query.Contains(branch.DisplayName,StringComparison.OrdinalIgnoreCase)));
                var rejectedUnverified=externalKnowledge.Count(snippet=>(snippet.BranchId==branch.WideBranchId||(snippet.BranchId is null&&snippet.Query.Contains(branch.DisplayName,StringComparison.OrdinalIgnoreCase)))&&string.Equals(snippet.PropositionSupportStatus,PropositionStatusUnverified,StringComparison.Ordinal));
                var admitted=CountAdmittedExternalEvidence(branch,externalKnowledge);
                var maxRelevance=externalKnowledge
                    .Where(snippet=>(snippet.BranchId==branch.WideBranchId||(snippet.BranchId is null&&snippet.Query.Contains(branch.DisplayName,StringComparison.OrdinalIgnoreCase)))&&!string.Equals(snippet.PropositionSupportStatus,PropositionStatusUnverified,StringComparison.Ordinal))
                    .Select(snippet=>ComputeSnippetRelevance(snippet,configuration))
                    .DefaultIfEmpty(0m)
                    .Max();
                logger.LogInformation("LEGAL-TRACE stage=9-support branchId={BranchId} branch=\"{Branch}\" attributed={Attributed} rejectedUnverified={Rejected} accepted={Accepted} evidenceCount={EvidenceCount} maxRelevance={MaxRelevance:F2} evidenceSupport={EvidenceSupport:F2} poloxiConfidence={PoloxiConfidence:F2}",branch.WideBranchId,branch.DisplayName,attributedAll,rejectedUnverified,admitted,branch.EvidenceCount,maxRelevance,branch.EvidenceSupport,branch.PoloxiConfidence);
            }

            // ── V2.2 Information-Directed Exploration ─────────────────────────────────
            // "Don't explore everything. Explore what will teach you the most."
            // Deterministic Shannon entropy decides WHETHER more information is needed; a single
            // batched LLM call ESTIMATES which branches are most valuable to investigate
            // (EstimatedInformationValue); POLOXI deterministically adjusts, selects, retrieves in
            // parallel, reweights, and MEASURES ActualInformationGain = EntropyBefore - EntropyAfter.
            // Fail-soft: any estimator/entropy failure skips the round and continues V2.1 behavior.
            var totalActualInformationGain=0m;
            var informationRounds=new List<WideInformationRoundDto>();
            // V3.0 Evidence-Guided Adaptive Narrowing: per-round deterministic narrowing audit plus
            // cross-round memory (support at branch resolution for reopen detection; candidate states
            // for transition provenance). Fail-soft: any narrowing failure degrades to V2.x behavior.
            var narrowingIterations=new List<WideNarrowingIterationDto>();
            var branchSupportAtResolution=new Dictionary<Guid,decimal>();
            var previousCandidateStates=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            // V2.6 Candidate Stability: deterministic per-round ranking snapshots (no LLM). If added
            // evidence stops changing the ranking, that is a convergence signal independent of entropy.
            var roundRankings=new List<string[]>();
            var informationTargetCount=0;
            var informationRetrievalCount=0;
            var externalKnowledgeAll=externalKnowledge.ToList();
            // V2.3: candidate universe accumulated across rounds — the falsifiable candidate names the
            // estimator predicts. When the hierarchy is dimension-dominated, entropy is measured over
            // this candidate competition instead of complementary dimensions.
            var candidateUniverse=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // V2.4 Early Candidate Harvest: deterministically extract candidate names from the external
            // result sets already retrieved (proper-noun phrases recurring across independent snippets).
            // No LLM call — this gives the information rounds a real candidate universe up front so
            // Information Gain targets "which candidate wins" from round 1, not after competition.
            candidateUniverse.UnionWith(HarvestCandidateNames(externalKnowledgeAll));
            // Canonical Decision Outcome injection (migration 0396): on a legal EVALUATE run, seed the
            // candidate universe with the DB-backed first-class outcome candidates for the resolved pack
            // (e.g. PI C1-C5) BEFORE enumeration seeding. Emergent harvest/enumeration alone never guaranteed
            // these outcomes, so the Decision Outcome cards were starved and competition stalled below two
            // delivered candidates. These are the competing RESOLUTIONS/STATUSES only; the determining FACTORS
            // (liability, causation, comparative fault, damages, statutory applicability) remain shared
            // evaluation-hierarchy nodes and are never injected here. Fail-soft: empty set changes nothing.
            if(IsLegalDecisionEvaluationRun&&_canonicalOutcomeCandidates is{Count:>0})
                candidateUniverse.UnionWith(_canonicalOutcomeCandidates.Where(IsCanonicalOutcomeEligible).Select(outcome=>outcome.Name));
            // query so the universe is never limited to the handful of names the initial snippets
            // happened to mention (nationwide search spaces were reaching competition with 3 names).
            // Seeds are UNTRUSTED (mini-tier model): each passes the deterministic validity filters
            // here and still has to earn evidence support at the existing admission gates - the gates
            // are never lowered. A short verification retrieval per seed batch gives real seeds the
            // chance to accumulate the host support the gates require. Fail-soft: enumeration or
            // verification failure degrades to the harvested universe.
            if(configuration.EnableInformationValue&&candidateSeedTask is not null)
            {
                var seeds=await candidateSeedTask;
                var queryTopicSeedTokens=BuildQueryTopicTokens(request.Query);
                // Candidate eligibility must be stable for the same proposed name and query. Retrieved
                // corpus capitalization may vary between runs, so it cannot authoritatively reject a
                // seed; every accepted seed still has to earn support at the evidence admission gates.
                var validSeeds=seeds.Where(seed=>(IsValidCandidateForContract(seed,queryContract)||IsDecisionOutcomeCandidate(seed))&&!IsQueryTopicEcho(seed,queryTopicSeedTokens)&&!candidateUniverse.Contains(seed)).Take(20).ToArray();
                if(validSeeds.Length>0)
                {
                    candidateUniverse.UnionWith(validSeeds);
                    var verification=await GatherSeedVerificationKnowledgeAsync(request,executionId,validSeeds,cancellationToken);
                    if(verification.Count>0)
                    {
                        var knownUrls=externalKnowledgeAll.Select(snippet=>snippet.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        externalKnowledgeAll.AddRange(verification.Where(snippet=>!knownUrls.Contains(snippet.Url)));
                        candidateUniverse.UnionWith(HarvestCandidateNames(externalKnowledgeAll));
                    }
                }
            }
            var initialEntropy=ComputeUncertainty(configuration,survivorsFinal,candidateUniverse,evidence,externalKnowledgeAll,queryContract);
            var finalEntropy=initialEntropy;
            MarkPhase("INFO_VALUE_ROUNDS");
            if(configuration.EnableInformationValue&&survivorsFinal.Length>0)
            {
                var weakRounds=0;
                // V2.5 Marginal Information Value state: which branches were already investigated and
                // how effective the previous round actually was. A good player never asks the same
                // question twice unless the first answer demonstrably helped.
                var investigationCounts=new Dictionary<Guid,int>();
                    var priorRoundEffectiveness=1m;
                for(var round=1;round<=effectiveInformationRounds;round++)
                {
                    // V2.5: freeze the candidate population for this round. EntropyBefore and EntropyAfter
                    // MUST be measured over the IDENTICAL candidate set, otherwise Hmax=log2(N) shifts and
                    // ActualInformationGain compares incomparable distributions. Names discovered during
                    // this round join the NEXT round's basis instead.
                    var roundCandidateBasis=candidateUniverse.ToArray();
                    var entropyBefore=ComputeUncertainty(configuration,survivorsFinal,roundCandidateBasis,evidence,externalKnowledgeAll,queryContract);
                    finalEntropy=entropyBefore;
                    if(entropyBefore.NormalizedEntropy<configuration.InformationValueTriggerEntropy)break;
                    if(llmCalls+2>configuration.MaximumTotalLlmCalls)break;
                    try
                    {
                        // One batched estimate for all eligible (ACTIVE/SECONDARY) branches.
                        var eligible=survivorsFinal.Where(branch=>branch.BranchStateCode is WideBranchStates.Active or WideBranchStates.Secondary).ToArray();
                        if(eligible.Length<2)break;
                        // Phase 1 (VNext) contested-pair context: tell the estimator WHERE the unresolved
                        // bottleneck is (deterministic leader vs runner-up over the frozen candidate basis).
                        // Prompt-context only — scoring, selection, and narrowing are untouched.
                        var contestedPair=DescribeContestedPair(roundCandidateBasis,evidence,externalKnowledgeAll);
                        var proposal=await EstimateInformationValueAsync(request,configuration,eligible,entropyBefore,queryContract,contestedPair,cancellationToken);
                        llmCalls++;
                        if(proposal is null||proposal.Targets.Count==0)break;
                        // Index eligible branches by code for target lookup. Branch codes are expected to be
                        // unique per run, but a degenerate run can surface two eligible branches sharing one
                        // code (e.g. duplicate "WAGE_LOSS_CLAIMED" factor branches); a plain ToDictionary would
                        // throw. Collapse duplicates deterministically to the highest-confidence branch so the
                        // round proceeds instead of faulting the whole background operation.
                        var branchesByCode=eligible
                            .GroupBy(branch=>branch.BranchCode,StringComparer.OrdinalIgnoreCase)
                            .ToDictionary(group=>group.Key,group=>group.OrderByDescending(branch=>branch.PoloxiConfidence).First(),StringComparer.OrdinalIgnoreCase);
                        var maxConfidence=Math.Max(eligible.Max(branch=>branch.PoloxiConfidence),.0001m);
                        // Candidate discrimination need is high when eligible branch scores are tightly packed.
                        var orderedConfidences=eligible.Select(branch=>branch.PoloxiConfidence).OrderByDescending(value=>value).ToArray();
                        var topMargin=orderedConfidences.Length>1?orderedConfidences[0]-orderedConfidences[1]:1m;
                        var candidateNeed=Math.Clamp(1m-topMargin*5m,0,1);
                        var roundId=Guid.NewGuid();
                        var targetRecords=new List<WideInformationTargetRecord>();
                        var targetDtos=new List<WideInformationTargetDto>();
                        var predictionRecords=new List<WideInformationPredictionRecord>();
                        var scored=new List<(WideBranchRecord Branch,WideInformationTargetProposal Target,decimal Raw,decimal Adjusted)>();
                        foreach(var target in proposal.Targets)
                        {
                            if(!branchesByCode.TryGetValue(target.BranchCode,out var branch))continue;
                            if(!ValidateCategories(target))continue;
                            // Deterministic conversion of categorical judgments; redundancy penalizes.
                            // Criterion weights are DB-calibrated (see migration 0164); defaults match the original constants.
                            var raw=Math.Clamp(
                                configuration.CriterionUncertaintyWeight*CategoryValue(configuration,target.Uncertainty)
                                +configuration.CriterionRankingImpactWeight*CategoryValue(configuration,target.RankingImpact)
                                +configuration.CriterionDiscriminationWeight*CategoryValue(configuration,target.CandidateDiscrimination)
                                +configuration.CriterionEvidenceAvailabilityWeight*CategoryValue(configuration,target.EvidenceAvailability)
                                +configuration.CriterionNoveltyWeight*CategoryValue(configuration,target.Novelty)
                                -configuration.CriterionRedundancyPenalty*CategoryValue(configuration,target.Redundancy),0,1);
                            // Adjust with facts POLOXI already knows: evidence gap, branch importance, candidate closeness.
                            var evidenceGap=Math.Clamp(1m-branch.EvidenceSupport,0,1);
                            var branchImportance=Math.Clamp(branch.PoloxiConfidence/maxConfidence,0,1);
                            var adjusted=Math.Clamp(
                                configuration.InformationValueLlmWeight*raw
                                +configuration.InformationValueEvidenceGapWeight*evidenceGap
                                +configuration.InformationValueBranchWeight*branchImportance
                                +configuration.InformationValueCandidateNeedWeight*candidateNeed,0,1);
                            // V2.5 Marginal Information Value: POLOXI already KNOWS whether this branch was
                            // investigated before and whether the prior round actually reduced uncertainty.
                            // Repeats are deterministically discounted — novelty halves per prior
                            // investigation, further scaled by measured prior-round effectiveness — so
                            // AdjustedIV = EstimatedIV × Novelty × PriorRoundEffectiveness on repeats.
                            var priorInvestigations=investigationCounts.GetValueOrDefault(branch.WideBranchId);
                            if(priorInvestigations>0)
                            {
                                var noveltyFactor=Math.Clamp(1m/(1m+priorInvestigations),0,1);
                                adjusted=Math.Clamp(adjusted*noveltyFactor*Math.Clamp(priorRoundEffectiveness,.10m,1m),0,1);
                            }
                            // V3.6.1 calibration guard: after a measured weak round (actual gain below the
                            // minimum) the LLM's info-value estimates are demonstrably uncalibrated for THIS
                            // execution, so fresh-branch targets are also discounted by the measured prior
                            // effectiveness (floored at .25 so a single unlucky round cannot zero the pipeline).
                            // Only measured math changes the discount — never LLM self-reports.
                            else if(weakRounds>0)
                                adjusted=Math.Clamp(adjusted*Math.Clamp(priorRoundEffectiveness,.25m,1m),0,1);
                            scored.Add((branch,target,raw,adjusted));
                        }
                        if(scored.Count==0)break;
                        var selected=scored.Where(item=>item.Adjusted>=configuration.MinimumInformationValue)
                            .OrderByDescending(item=>item.Adjusted)
                            .Take(configuration.MaximumInformationTargetsPerRound)
                            .ToArray();
                        // Persist the round and ALL evaluated targets (selected and unselected) for auditability.
                        await wideRepository.SaveInformationRoundAsync(new(roundId,executionId,request.TenantId,round,entropyBefore.Entropy,entropyBefore.NormalizedEntropy,DateTime.UtcNow){EntropyBasisCode=entropyBefore.EntropyBasisCode,MaxEntropyBefore=entropyBefore.MaximumEntropy,PopulationCountBefore=entropyBefore.EligibleBranchCount},request.UserId,cancellationToken);
                        // Deterministic pre-retrieval baseline for every predicted candidate: the mention-weighted
                        // evidence signal BEFORE this round's targeted retrieval. Makes ranking predictions verifiable.
                        var predictedCandidates=scored.SelectMany(item=>item.Target.PredictedRankingChanges.Select(prediction=>prediction.Candidate.Trim()))
                            .Where(name=>!string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        candidateUniverse.UnionWith(predictedCandidates);
                        var baselineSignals=ComputeCandidateSignals(predictedCandidates,evidence,externalKnowledgeAll);
                        var baselineRanks=RankSignals(baselineSignals);
                        var selectionRank=0;
                        foreach(var item in scored.OrderByDescending(entry=>entry.Adjusted))
                        {
                            var isSelected=selected.Contains(item);
                            var rank=isSelected?++selectionRank:(int?)null;
                            var targetId=Guid.NewGuid();
                            targetRecords.Add(new(targetId,roundId,item.Branch.WideBranchId,request.TenantId,item.Target.Uncertainty,item.Target.RankingImpact,item.Target.CandidateDiscrimination,item.Target.EvidenceAvailability,item.Target.Novelty,item.Target.Redundancy,item.Raw,item.Adjusted,isSelected,rank,Truncate(item.Target.EvidenceTarget,1000),Truncate(item.Target.Rationale,1000))
                            {
                                PredictedRankingImpactCount=item.Target.PredictedRankingChanges.Count,
                                PredictedUpCount=item.Target.PredictedRankingChanges.Count(prediction=>prediction.Direction.Equals("UP",StringComparison.OrdinalIgnoreCase)),
                                PredictedDownCount=item.Target.PredictedRankingChanges.Count(prediction=>prediction.Direction.Equals("DOWN",StringComparison.OrdinalIgnoreCase))
                            });
                            targetDtos.Add(new(item.Branch.DisplayName,item.Target.Uncertainty,item.Target.RankingImpact,item.Target.CandidateDiscrimination,item.Target.EvidenceAvailability,item.Target.Novelty,item.Target.Redundancy,item.Raw,item.Adjusted,isSelected,rank,item.Target.EvidenceTarget,item.Target.Rationale));
                            // Falsifiable per-candidate ranking predictions from the same batched call, stamped with
                            // the deterministic pre-retrieval baseline so POLOXI can verify them after the round.
                            foreach(var prediction in item.Target.PredictedRankingChanges)
                            {
                                var candidateKey=prediction.Candidate.Trim();
                                predictionRecords.Add(new(Guid.NewGuid(),targetId,request.TenantId,Truncate(candidateKey,300)!,prediction.Direction.ToUpperInvariant(),prediction.Magnitude.ToUpperInvariant())
                                {
                                    ScoreBefore=baselineSignals.GetValueOrDefault(candidateKey),
                                    RankBefore=baselineRanks.TryGetValue(candidateKey,out var rankBefore)?rankBefore:null
                                });
                            }
                        }
                        await wideRepository.SaveInformationTargetsAsync(targetRecords,request.UserId,cancellationToken);
                        await wideRepository.SaveInformationPredictionsAsync(predictionRecords,request.UserId,cancellationToken);
                        informationTargetCount+=targetRecords.Count;
                        if(selected.Length==0)
                        {
                            informationRounds.Add(new(round,entropyBefore.Entropy,entropyBefore.NormalizedEntropy,null,null,null,null,targetDtos){EntropyBasisCode=entropyBefore.EntropyBasisCode,MaxEntropyBefore=entropyBefore.MaximumEntropy,PopulationCountBefore=entropyBefore.EligibleBranchCount});
                            break; // NO_HIGH_VALUE_INVESTIGATION: nothing worth retrieving.
                        }
                        // Targeted parallel retrieval: evidence target text focuses the query per branch.
                        var retrievalBranches=selected.Select(item=>string.IsNullOrWhiteSpace(item.Target.EvidenceTarget)?item.Branch:item.Branch with{SearchText=Truncate(item.Target.EvidenceTarget,400)}).ToArray();
                        var newKnowledge=await GatherExternalKnowledgeAsync(request,executionId,retrievalBranches,configuration.ExternalRetrievalConcurrency,proposedAuthorityLeads,configuration.ExternalGroundingBudgetSeconds,cancellationToken);
                        // V3.6.1: rounds frequently re-surface URLs already in the pool (cache-first
                        // retrieval); duplicates would double-count evidence signals and inflate the
                        // disclosed evidence total, so only genuinely new URLs join the pool.
                        var poolUrls=externalKnowledgeAll.Select(snippet=>snippet.Url).Where(url=>!string.IsNullOrWhiteSpace(url)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        var freshKnowledge=newKnowledge.Where(snippet=>string.IsNullOrWhiteSpace(snippet.Url)||poolUrls.Add(snippet.Url)).ToArray();
                        informationRetrievalCount+=freshKnowledge.Length;
                        externalKnowledgeAll.AddRange(freshKnowledge);
                        // V2.4: newly retrieved snippets may name candidates not yet in the universe.
                        // V3.0 discovery admission gate (Invariant 3): when adaptive narrowing is enabled,
                        // a newly discovered name joins the universe ONLY with sufficient distinct-host
                        // attestation, within the per-round admission budget. Rejections are disclosed.
                        var harvestedNames=HarvestCandidateNames(externalKnowledgeAll);
                        WideNarrowingPolicy.ExpansionResult? expansion=null;
                        if(configuration.EnableAdaptiveNarrowing)
                        {
                            var discoveredNames=harvestedNames.Where(name=>!candidateUniverse.Contains(name)).ToArray();
                            expansion=WideNarrowingPolicy.EvaluateExpansion(discoveredNames,externalKnowledgeAll,configuration);
                            candidateUniverse.UnionWith(expansion.AdmittedNames);
                        }
                        else candidateUniverse.UnionWith(harvestedNames);
                        // Normal POLOXI scoring/reweighting on the enriched evidence pool (never LLM-calculated).
                        survivorsFinal=survivorsFinal.Select(branch=>
                        {
                            var support=ComputeEvidenceSupport(branch,evidence,externalKnowledgeAll,configuration);
                            var poloxiConfidence=Math.Clamp(configuration.PriorWeight*branch.InterpretationPrior+configuration.EvidenceWeight*support,0,1);
                            var state=branch.BranchStateCode==WideBranchStates.Pruned?WideBranchStates.Pruned
                                :poloxiConfidence>=configuration.SecondaryBranchThreshold?WideBranchStates.Active
                                :poloxiConfidence>=configuration.DormantBranchThreshold?WideBranchStates.Secondary
                                :WideBranchStates.Dormant;
                            return branch with{EvidenceSupport=support,PoloxiConfidence=poloxiConfidence,BranchStateCode=state};
                        }).ToArray();
                        foreach(var branch in survivorsFinal)
                            allBranches[allBranches.FindIndex(item=>item.WideBranchId==branch.WideBranchId)]=branch;
                        // Measure ActualInformationGain mathematically on the SAME basis AND the SAME frozen
                        // candidate population the round started with; preserve negative deltas for
                        // diagnostics — evidence can legitimately INCREASE uncertainty (it revealed
                        // overconfidence). Fractional bits are preserved at 4-decimal precision.
                        var entropyAfter=ComputeUncertainty(configuration,survivorsFinal,roundCandidateBasis,evidence,externalKnowledgeAll,queryContract);
                        var rawDelta=entropyBefore.Entropy-entropyAfter.Entropy;
                        var actualGain=Math.Max(0,rawDelta);
                        totalActualInformationGain+=actualGain;
                        // V2.5: record which branches were actually investigated this round and how effective
                        // the round was, so the next round's marginal IV can discount unproductive repeats.
                        foreach(var item in selected)investigationCounts[item.Branch.WideBranchId]=investigationCounts.GetValueOrDefault(item.Branch.WideBranchId)+1;
                        priorRoundEffectiveness=entropyBefore.Entropy<=0?0m:Math.Clamp(actualGain/entropyBefore.Entropy*4m,0,1);
                        finalEntropy=entropyAfter;
                        await wideRepository.CompleteInformationRoundAsync(request.TenantId,request.UserId,roundId,entropyAfter.Entropy,entropyAfter.NormalizedEntropy,actualGain,rawDelta,selected.Length,entropyAfter.MaximumEntropy,entropyAfter.EligibleBranchCount,cancellationToken);
                        // V2.2 prediction verification: re-measure the SAME deterministic candidate signal on the
                        // enriched evidence pool and grade each LLM ranking prediction (DirectionCorrect /
                        // MagnitudeCorrect). Calibration data — the LLM predicted; POLOXI measured.
                        if(predictionRecords.Count>0)
                        {
                            var afterSignals=ComputeCandidateSignals(predictedCandidates,evidence,externalKnowledgeAll);
                            var afterRanks=RankSignals(afterSignals);
                            var outcomes=predictionRecords.Select(record=>
                            {
                                var before=record.ScoreBefore??0m;
                                var after=afterSignals.GetValueOrDefault(record.CandidateName);
                                var delta=after-before;
                                var relative=before<=0m?(delta>0m?1m:0m):Math.Abs(delta)/before;
                                var actualMagnitude=delta==0m?"NONE":relative<.15m?"LOW":relative<.5m?"MEDIUM":"HIGH";
                                var actualDirection=delta>0m?"UP":delta<0m?"DOWN":null;
                                var directionCorrect=actualDirection is null
                                    ?record.PredictedMagnitude.Equals("NONE",StringComparison.OrdinalIgnoreCase)
                                    :record.PredictedDirection.Equals(actualDirection,StringComparison.OrdinalIgnoreCase);
                                var magnitudeCorrect=record.PredictedMagnitude.Equals(actualMagnitude,StringComparison.OrdinalIgnoreCase);
                                return record with{ScoreAfter=after,RankAfter=afterRanks.TryGetValue(record.CandidateName,out var rankAfter)?rankAfter:null,ActualDirection=actualDirection,ActualMagnitude=actualMagnitude,DirectionCorrect=directionCorrect,MagnitudeCorrect=magnitudeCorrect};
                            }).ToArray();
                            await wideRepository.UpdateInformationPredictionOutcomesAsync(request.TenantId,outcomes,cancellationToken);
                        }
                        informationRounds.Add(new(round,entropyBefore.Entropy,entropyBefore.NormalizedEntropy,entropyAfter.Entropy,entropyAfter.NormalizedEntropy,actualGain,rawDelta,targetDtos){EntropyBasisCode=entropyBefore.EntropyBasisCode,MaxEntropyBefore=entropyBefore.MaximumEntropy,PopulationCountBefore=entropyBefore.EligibleBranchCount,MaxEntropyAfter=entropyAfter.MaximumEntropy,PopulationCountAfter=entropyAfter.EligibleBranchCount});
                        // V2.6: snapshot the deterministic candidate ordering on the enriched evidence pool.
                        if(roundCandidateBasis.Length>0)
                        {
                            var roundSignals=ComputeCandidateSignals(roundCandidateBasis,evidence,externalKnowledgeAll);
                            roundRankings.Add(roundSignals.OrderByDescending(entry=>entry.Value).Select(entry=>entry.Key).ToArray());
                        }
                        // ── V3.0 Evidence-Guided Adaptive Narrowing ──────────────────────────────────
                        // Deterministic, zero-LLM: resolve settled branches, reopen branches whose
                        // evidence materially changed, transition candidate states, and record the
                        // round's directional trend with full transition provenance.
                        if(configuration.EnableAdaptiveNarrowing)
                        {
                            try
                            {
                                var activeBranchesBefore=eligible.Length;
                                var adjustedByBranch=scored.GroupBy(item=>item.Branch.WideBranchId).ToDictionary(group=>group.Key,group=>group.Max(item=>item.Adjusted));
                                var branchResult=WideNarrowingPolicy.EvaluateBranches(survivorsFinal,adjustedByBranch,branchSupportAtResolution,configuration);
                                foreach(var branchId in branchResult.ResolvedBranchIds)
                                    branchSupportAtResolution[branchId]=survivorsFinal.First(branch=>branch.WideBranchId==branchId).EvidenceSupport;
                                foreach(var branchId in branchResult.ReopenedBranchIds)
                                    branchSupportAtResolution.Remove(branchId);
                                if(branchResult.ResolvedBranchIds.Count>0||branchResult.ReopenedBranchIds.Count>0)
                                {
                                    survivorsFinal=survivorsFinal.Select(branch=>
                                        branchResult.ResolvedBranchIds.Contains(branch.WideBranchId)?branch with{BranchStateCode=WideBranchStates.Resolved}
                                        :branchResult.ReopenedBranchIds.Contains(branch.WideBranchId)?branch with{BranchStateCode=WideBranchStates.Active}
                                        :branch).ToArray();
                                    foreach(var branch in survivorsFinal)
                                        allBranches[allBranches.FindIndex(item=>item.WideBranchId==branch.WideBranchId)]=branch;
                                }
                                var candidateSignals=ComputeCandidateSignals(roundCandidateBasis,evidence,externalKnowledgeAll);
                                var candidateResult=WideNarrowingPolicy.EvaluateCandidates(candidateSignals,externalKnowledgeAll,previousCandidateStates,configuration);
                                foreach(var(candidateName,candidateState)in candidateResult.CandidateStates)
                                    previousCandidateStates[candidateName]=candidateState;
                                var transitions=branchResult.Transitions.Concat(expansion?.Transitions??[]).Concat(candidateResult.Transitions).ToArray();
                                var activeBranchesAfter=survivorsFinal.Count(branch=>branch.BranchStateCode is WideBranchStates.Active or WideBranchStates.Secondary);
                                var admittedCount=expansion?.AdmittedNames.Count??0;
                                var notAdmittedCount=expansion?.RejectedNames.Count??0;
                                var trend=WideNarrowingPolicy.ComputeTrend(activeBranchesBefore,activeBranchesAfter,roundCandidateBasis.Length,candidateUniverse.Count,branchResult.ReopenedBranchIds.Count,admittedCount,entropyAfter.NormalizedEntropy,configuration.InformationValueTriggerEntropy,actualGain);
                                var iterationDto=new WideNarrowingIterationDto(round,trend,activeBranchesBefore,activeBranchesAfter,roundCandidateBasis.Length,candidateUniverse.Count,entropyBefore.NormalizedEntropy,entropyAfter.NormalizedEntropy,actualGain,transitions){AdmittedCandidateCount=admittedCount,DiscoveredNotAdmittedCount=notAdmittedCount,ResolvedBranchCount=branchResult.ResolvedBranchIds.Count,ReopenedBranchCount=branchResult.ReopenedBranchIds.Count};
                                await wideRepository.SaveNarrowingIterationAsync(new(Guid.NewGuid(),executionId,request.TenantId,round,trend,activeBranchesBefore,activeBranchesAfter,roundCandidateBasis.Length,candidateUniverse.Count,entropyBefore.NormalizedEntropy,entropyAfter.NormalizedEntropy,actualGain,branchResult.ResolvedBranchIds.Count,branchResult.ReopenedBranchIds.Count,admittedCount,notAdmittedCount,JsonSerializer.Serialize(transitions,JsonOptions)),request.UserId,cancellationToken);
                                narrowingIterations.Add(iterationDto);
                            }
                            catch(Exception exception) when(exception is not OperationCanceledException)
                            {
                                // Fail-soft (V3.0 invariant): a narrowing failure must never break the
                                // information round — degrade to V2.x behavior and continue.
                            }
                        }
                        // Stall detection: stop after consecutive weak rounds (INFORMATION_GAIN_STALLED).
                        weakRounds=actualGain<configuration.MinimumActualInformationGain?weakRounds+1:0;
                        if(weakRounds>=configuration.InformationNoProgressRounds)break;
                    }
                    catch(Exception exception) when(exception is AiProviderUnavailableException or TimeoutException or JsonException)
                    {
                        break; // Fail-soft: continue the stable V2.1 pipeline without information targeting.
                    }
                }
            }
            externalKnowledge=externalKnowledgeAll;
            // One round trip persists all final branch scores/states (same audit data as before).
            // Started here and awaited after answer composition so the SQL write overlaps the LLM call.
            var scorePersistTask=wideRepository.UpdateWideBranchScoresAsync(request.TenantId,survivorsFinal.Select(branch=>new WideBranchScoreUpdate(branch.WideBranchId,branch.BranchStateCode,branch.InterpretationPrior,branch.EvidenceSupport,branch.PoloxiConfidence)).ToArray(),cancellationToken);
            WideAnswerProposal answer;
            var answerStatus="COMPLETED";
            string? providerCodeUsed=null,modelCodeUsed=null;
            MarkPhase("ANSWER_COMPOSE");
            try
            {
                (answer,providerCodeUsed,modelCodeUsed)=await ComposeAnswerAsync(request,survivorsFinal,ranked,aggregateConfidence,externalKnowledge,queryContract,cancellationToken);
                llmCalls++;
            }
            catch(Exception exception) when(exception is AiProviderUnavailableException or TimeoutException)
            {
                answerStatus="UNAVAILABLE";
                answer=new(string.Empty,ranked.Length>0?"PARTIALLY_VERIFIED":"INTERPRETIVE",aggregateConfidence,[],ranked.Select(item=>item.RankNumber).ToArray());
            }
            await scorePersistTask;
            // Relevance validation: keep only evidence the answer LLM judged relevant to the question.
            // Keyword grounding can match superficially (for example a name token matching unrelated
            // records); such evidence must not surface or inflate confidence.
            var relevantNumbers=(answer.RelevantEvidenceNumbers??[]).ToHashSet();
            var relevantEvidence=ranked.Where(item=>relevantNumbers.Contains(item.RankNumber)).ToArray();
            // Matter-fact evidence is deterministic, already fact-binding-gated grounding and is not part of
            // the LLM-numbered external ranking, so fold the admitted rows in directly. This makes the
            // reported EnterpriseEvidenceCount reflect the saved matter data (policy/injuries/bills/etc.)
            // instead of the historical "0 enterprise evidence".
            if(matterFactEvidenceAdmitted.Count>0)
                relevantEvidence=relevantEvidence.Concat(matterFactEvidenceAdmitted).ToArray();
            if(answer.VerificationCode=="INTERPRETIVE"||relevantEvidence.Length==0)aggregateConfidence=Math.Min(aggregateConfidence,Math.Clamp(answer.Confidence,0,1));
            // V2.1 Candidate x Branch competition: extract candidates from the interpretive result sets,
            // enforce hard constraints (PRUNED with a reason, never silently dropped), and compute a
            // composite ranking weighted by branch POLOXI confidence. Fail-soft: empty on LLM failure.
            var interpretiveResults=MapInterpretiveResults(answer,survivorsFinal,externalKnowledge,IsLegalDecisionEvaluationRun);
            IReadOnlyCollection<WideCandidateDto> candidates=[];
            // V3.1 answer-kind routing: the FIRST LLM reply (query contract) decides the task type.
            // CONTENT_ENUMERATION queries ask for pieces of content (exam questions, tips, examples),
            // not named entities — running the Candidate Competition would force topic vocabulary
            // ("Exam", "Questions") into candidate slots, producing rankings that contradict the
            // interpretive answer. Route such queries to the interpretive composition instead.
            // V3.2.3: the contract's AnswerKind is authoritative here — on a continuation it was
            // inherited from the original run (carry-forward), so a genuinely enumerative original
            // task stays interpretive while a ranking task keeps its Candidate Competition. Only a
            // continuation WITHOUT a carried-forward kind (old client) forces the competition, because
            // the re-classified kind is untrustworthy on answer-polluted text.
            var isContentEnumeration=SkipsCandidateCompetition(configuration,queryContract)
                &&(string.IsNullOrWhiteSpace(request.ClarificationAnswer)||NormalizeAnswerKind(configuration,request.OriginalAnswerKind)is{Length:>0});
            // V3.7 mid-run reclassification checkpoint: Stage 0 can misclassify a choose-one selection
            // as a non-competition kind, but the interpretive results are ground truth — when multiple
            // DISTINCT NAMED candidates emerged across branches, the task demonstrably IS an entity
            // competition and skipping it would deliver an unaudited pick. Deterministic, zero-LLM:
            // count distinct interpretive item names; two or more re-enable the competition. Genuine
            // content-enumeration output (question texts, tips) stays skipped because its "items" are
            // produced content under a kind whose lookup row disables competition AND that carried
            // no ranking concept; a rankingConcept on the contract is direct competition evidence.
            if(isContentEnumeration&&!string.IsNullOrWhiteSpace(queryContract?.RankingConcept))
            {
                var distinctNamedCandidates=interpretiveResults.SelectMany(result=>result.Items.Select(item=>item.Name.Trim()))
                    .Where(name=>name.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                if(distinctNamedCandidates>=2)isContentEnumeration=false;
            }
            // R2 LEGAL_DECISION competition gate: a matter-backed EVALUATE run adjudicates COMPETING legal
            // dispositions, but its AnswerKind is RESOLUTION (or null), which RequiresRankingCompletion does
            // not recognize — so the Candidate x Branch competition was never requested and dispositions
            // stayed as L1 interpretation branches. Require the competition for a legal EVALUATE run whenever
            // the interpretive layer surfaced competing outcomes, strictly gated to matter-backed EVALUATE
            // (not a HardConstraint ImplementDraft, not a non-legal RESOLUTION run) so nothing else regresses.
            var rankingCompletionRequired=RequiresRankingCompletion(configuration,queryContract,isContentEnumeration,interpretiveResults)
                ||(IsLegalDecisionEvaluationRun&&!isContentEnumeration&&interpretiveResults.Any(result=>result.Items.Count>0));
            // R4 Outcome-Dependency Normalization Gate: on a matter-backed legal EVALUATE run (and only when
            // the DB flag is enabled), route the proposed dispositions through the SHARED normalization gate
            // BEFORE candidate competition. The gate deterministically classifies semantic roles, normalizes
            // material legal identity (MERGE/KEEP_DISTINCT/REQUIRES_REVIEW), registers shared dependencies,
            // and validates a RegistrationPlan. When the plan is valid, the eligible representative candidates
            // REPLACE the raw string universe fed into the competition so the normalized pool (not the raw
            // interpretation groups) drives the Candidate x Dependency ranking. Fail-soft: a null result or a
            // plan that is not valid leaves the unchanged universe in place. Changes no scoring/evidence rule.
            var competitionBasis=(IReadOnlyCollection<string>)candidateUniverse;
            _rankingCompletionRequired=rankingCompletionRequired;
            _gateMode=!IsLegalDecisionEvaluationRun
                ? "DISABLED (not a legal EVALUATE run)"
                : !configuration.EnableLegalDecisionNormalizationGate
                    ? "DISABLED (feature flag off)"
                    : !rankingCompletionRequired
                        ? "SHADOW (enabled but ranking completion not requested)"
                        : "ENABLED";
            if(IsLegalDecisionEvaluationRun&&configuration.EnableLegalDecisionNormalizationGate&&rankingCompletionRequired)
            {
                _legalNormalization=RunLegalDecisionNormalizationGate(candidateUniverse,survivorsFinal,interpretiveResults);
                if(_legalNormalization is{} normalization)
                {
                    var d=normalization.GateResult.Diagnostics;
                    if(normalization.Plan.IsValid&&normalization.EligibleCandidateNames.Count>0)
                    {
                        competitionBasis=normalization.EligibleCandidateNames;
                        _normalizationGateStatus=$"REGISTERED (normalized={d.NormalizedCandidates}, eligible={d.EligibleCandidateCount}, deferred={d.DeferredCandidateCount}, deps={d.SharedDependencies}, relations={d.ValidatedRelationCount})";
                    }
                    else
                    {
                        _normalizationGateStatus=$"PLAN_INVALID (normalized={d.NormalizedCandidates}, eligible={d.EligibleCandidateCount}, deps={d.SharedDependencies})";
                    }
                    logger.LogInformation("Wide2 legal-decision normalization gate for matter {MatterId}: {Status}. Registered candidate ids: {Ids}.",_matterContext!.MatterId,_normalizationGateStatus,string.Join(",",normalization.Plan.EligibleCandidateSemanticIds));
                }
                else
                {
                    _normalizationGateStatus="SKIPPED (no projectable dispositions or fail-soft skip)";
                }
            }
            // Canonical outcome preservation (migration 0451): the two Decision Contracts
            // (PROCEDURAL_DISPOSITION P1-P4 and MATTER_RESOLUTION M1-M6) are INDEPENDENT and each must keep its
            // full DB-backed candidate set regardless of what the matter's requested disposition is. The
            // normalization gate above REPLACES competitionBasis with its eligible representatives, and because a
            // procedural request (e.g. "summary judgment for the movant") normalizes/defers the MATTER_RESOLUTION
            // candidates, the M-series would silently vanish from the competition. Re-union every eligible
            // canonical pack outcome so BOTH contracts' candidates survive the gate. This runs for all legal
            // EVALUATE runs (not only _useDomainPack) because the canonical set is seeded for the matter's pack and
            // relative support is computed per DecisionContractCode downstream, keeping the denominators separate.
            // Fail-soft: an empty canonical set leaves competitionBasis unchanged.
            if(IsLegalDecisionEvaluationRun&&_canonicalOutcomeCandidates is{Count:>0})
            {
                var preservedCanonical=_canonicalOutcomeCandidates
                    .Where(IsCanonicalOutcomeEligible)
                    .Select(outcome=>outcome.Name)
                    .Where(name=>!string.IsNullOrWhiteSpace(name))
                    .ToArray();
                var missingCanonical=preservedCanonical
                    .Where(name=>!competitionBasis.Contains(name,StringComparer.OrdinalIgnoreCase))
                    .ToArray();
                if(missingCanonical.Length>0)
                {
                    competitionBasis=competitionBasis
                        .Concat(missingCanonical)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    logger.LogInformation("Wide2 canonical outcome preservation for matter {MatterId}: restored {Count} DB-backed contract outcome(s) dropped by the normalization gate ({Names}). Both decision contracts keep their full candidate set.",_matterContext?.MatterId,missingCanonical.Length,string.Join(", ",missingCanonical));
                }
            }
            // Deterministic outcome firewall: on a legal EVALUATE run the competition basis must contain ONLY
            // candidates that name a disposition the tribunal can reach. When the normalization gate is in
            // SHADOW/DISABLED mode, is SKIPPED, or yields a PLAN_INVALID result, the raw harvested
            // candidateUniverse flows through unchanged - which is how evidence/record/imaging artifacts
            // (e.g. "Lumbar MRI", "Perioperative records") were reaching the Competing Outcome cards with 0%
            // support. Re-classify each basis name with the SHARED gate classifier and drop any whose semantic
            // role is not a competing disposition (substantive/conditional resolution or terminating procedural
            // consequence). Canonical DB-backed pack outcomes are always preserved (they are appended just
            // below and whitelisted here), and genuine noun-form dispositions survive because the classifier
            // defaults unknown legal text to SubstantiveResolution. Fail-soft: never empties a non-empty basis.
            if(IsLegalDecisionEvaluationRun)
            {
                var canonicalOutcomeNames=_canonicalOutcomeCandidates is{Count:>0}
                    ? _canonicalOutcomeCandidates.Select(o=>o.Name).Where(n=>!string.IsNullOrWhiteSpace(n)).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var filteredBasis=competitionBasis
                    .Where(name=>canonicalOutcomeNames.Contains(name)||IsEligibleDispositionName(name))
                    .ToArray();
                if(filteredBasis.Length>0&&filteredBasis.Length<competitionBasis.Count)
                {
                    var removed=competitionBasis.Where(n=>!filteredBasis.Contains(n,StringComparer.OrdinalIgnoreCase)).ToArray();
                    logger.LogInformation("Wide2 outcome firewall for matter {MatterId}: withheld {Count} non-disposition artifact(s) from the competition basis ({Names}). These remain available as dependency/evidence inputs.",_matterContext?.MatterId,removed.Length,string.Join(", ",removed));
                    competitionBasis=filteredBasis;
                }
            }
            var effectiveContractCount=EffectiveRankingContractCount(configuration,queryContract,rankingCompletionRequired);
            // Use Domain Pack mode (default OFF): keep the LLM-proposed Decision Outcomes as the scored
            // outcome cards and ADD the resolved pack's DB-backed OutcomeCandidates to the competition basis
            // (union, not replace). Previously this REPLACED the basis with pack-only names, which dropped the
            // LLM outcome identities from the cards. Per the UseDomainPack presentation contract the LLM
            // outcomes are the C cards and the canonical pack outcome is shown as an advisory sub-line
            // underneath (resolved later in the Candidate Landscape composer via mappedOutcomeCodes). Union
            // keeps the pack outcomes eligible to compete without starving or overwriting emergent names.
            // Fail-soft: if no eligible outcomes resolve, the basis is unchanged. OFF path is byte-for-byte unchanged.
            if(_useDomainPack&&IsLegalDecisionEvaluationRun&&_canonicalOutcomeCandidates is{Count:>0})
            {
                var packOutcomes=_canonicalOutcomeCandidates
                    .Where(IsCanonicalOutcomeEligible)
                    .Select(outcome=>outcome.Name)
                    .Where(name=>!string.IsNullOrWhiteSpace(name))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if(packOutcomes.Length>0)
                {
                    competitionBasis=competitionBasis
                        .Concat(packOutcomes)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    logger.LogInformation("Wide2 Domain Pack mode: added {Count} DB-backed pack outcome(s) to the competition basis for matter {MatterId}; LLM-proposed outcomes retained as scored cards with advisory canonical mapping.",packOutcomes.Length,_matterContext!.MatterId);
                }
            }
            _competitionBasis=competitionBasis;
            MarkPhase("RANKING_COMPLETION");
            var completion=await CompleteRankingAsync(request,executionId,queryContract,survivorsFinal,interpretiveResults,competitionBasis,externalKnowledgeAll,configuration,llmCalls,rankingCompletionRequired,effectiveContractCount,cancellationToken);
            candidates=completion.Candidates;
            llmCalls=completion.LlmCalls;
            // ENFORCED channel scoring: fold verified Decision Channel contributions (Document Evidence,
            // Legal Authority, Human Intelligence, Investigation, Decision Contract, External Research, and
            // Media/Machine propositions) into the authoritative candidate ranking BEFORE readiness/status,
            // top-candidate derivation, and response assembly. Fully fail-soft and no-op off a legal matter.
            MarkPhase("CHANNEL_CONTRIB");
            candidates=await ApplyChannelContributionsAsync(request,candidates,cancellationToken);
            // Canonical contract landscape fallback (migration 0451). When the Candidate x Branch competition
            // delivered no contract-coded candidate rows (hierarchy narrowed entirely into dispositions with no
            // surviving scoring axis, so competition bailed with []), the UI would show NOTHING for the two
            // independent decision contracts. Surface the DB-backed canonical outcomes (P1-P4 and M1-M6) so BOTH
            // landscapes render, grouped by DecisionContractCode. These rows are HONESTLY unscored (CompositeScore
            // 0, no branch scores) so the readiness/competition status below still reports the run as
            // NO_COMPETING_CANDIDATES / REGISTERED_SCORING_BLOCKED - they disclose the candidate set, not a winner.
            if(IsLegalDecisionEvaluationRun
                &&!candidates.Any(c=>!string.IsNullOrWhiteSpace(c.DecisionContractCode))
                &&BuildCanonicalContractLandscapeCandidates() is {Count:>0} canonicalLandscape)
            {
                candidates=candidates.Concat(canonicalLandscape).ToArray();
                logger.LogInformation("Wide2 EVALUATE canonical contract landscape fallback for matter {MatterId}: surfaced {Count} DB-backed outcome(s) across decision contracts because competition produced no contract-coded rows.",_matterContext?.MatterId,canonicalLandscape.Count);
            }
            // R4 decision readiness: registration success is NOT an evidence-grounded decision. Record whether
            // authoritative scoring produced competing candidates or whether the unchanged evidence/readiness
            // rules blocked a winner, so a normalized-but-unsupported run is never reported as a decision.
            _scoredCandidateIds=candidates.Select(c=>c.DisplayName).Where(n=>!string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            // Registration/landscape fallback candidates are persisted with CompositeScore 0 and NO branch
            // scores when the Candidate x Branch competition was blocked (evidence/readiness gates). Counting
            // those as "competed" misreports a scoring-blocked run as RAN and makes the Overview render a
            // scored leader with "0% support" / "0 branches scored". A candidate only counts as COMPETED when
            // it carries a real scored signal (composite > 0 or at least one branch score).
            var scoredCandidateCount=candidates.Count(c=>!c.IsConstraintViolation&&(c.CompositeScore>0m||c.BranchScores.Count>0));
            if(IsLegalDecisionEvaluationRun&&_legalNormalization is{} reg&&reg.Plan.IsValid)
                _decisionReadinessStatus=scoredCandidateCount>=2
                    ? "CANDIDATES_REGISTERED_AND_COMPETED"
                    : scoredCandidateCount==1
                        ? "PROVISIONAL_LEADER (single grounded candidate; disclosed as risk-bearing, not an authoritative winner)"
                        : "REGISTERED_SCORING_BLOCKED (registration succeeded; evidence/readiness rules prevented an authoritative winner)";
            // R3 competition accountability: record a TYPED status for candidate competition so an EVALUATE
            // run can never silently deliver no competition. On a legal EVALUATE run the status is always
            // populated: RAN when SCORED competing candidates were produced, NO_COMPETING_CANDIDATES when the
            // pool stayed empty/degenerate or only unscored proposed outcomes survived, or NOT_REQUIRED when
            // ranking completion was not requested.
            _candidateCompetitionStatus=!IsLegalDecisionEvaluationRun
                ? _candidateCompetitionStatus
                : !rankingCompletionRequired
                    ? "NOT_REQUIRED"
                    : scoredCandidateCount>=2
                        ? $"RAN (universe={competitionBasis.Count}, accepted={scoredCandidateCount})"
                        : $"NO_COMPETING_CANDIDATES (universe={competitionBasis.Count}, accepted={scoredCandidateCount})";
            if(IsLegalDecisionEvaluationRun)
                logger.LogInformation("Wide2 EVALUATE candidate competition status for matter {MatterId}: {Status} (delivered {Delivered} candidate(s), universe {Universe}).",_matterContext!.MatterId,_candidateCompetitionStatus,DeliveredCandidateCount(candidates),competitionBasis.Count);
            // V2.9.2 Output Contract Validation: the delivered ranking must mechanically satisfy the
            // query contract. Requested 10 cities → 10 valid candidates; a shortfall is a validation
            // failure, not a composition style choice. One recovery pass re-runs the competition with
            // relaxed candidate discovery (single-source evidence names admitted) to widen the pool;
            // any remaining shortfall is DISCLOSED via the answer contract, never silently accepted.
            WideOutputContractResultDto? outputContract=null;
            // V3.1: the output contract counts VERIFIABLE CANDIDATES; a content-enumeration "top 100"
            // refers to content items delivered in the interpretive answer, so candidate-count
            // enforcement (and its recovery pass) would be a category error.
            // V3.5.2 Implicit-plural floor: ranking queries without an explicit count previously skipped
            // contract enforcement entirely, so a starved pool was silently accepted. Such queries now get
            // a default expected count so the SAME recovery pass fires — gates are never lowered; recovery
            // only credits additional independent support. Explicit counts keep exact contract semantics.
            if(!isContentEnumeration&&queryContract?.RequestedCount>0)
            {
                var contractCount=queryContract.RequestedCount.Value;
                var deliveredCount=DeliveredCandidateCount(candidates);
                outputContract=new(contractCount,deliveredCount,deliveredCount>=contractCount){RecoveryAttempted=completion.RecoveryAttempted};
            }
            // V3.6 Fix A: once the Candidate Competition has produced evidence-weighted quality scores,
            // the reported final uncertainty must reflect the RESOLVED competition — the winner-
            // probability entropy of the quality distribution — not the saturated mention-signal
            // entropy (which stays ~100% whenever every well-known candidate has abundant evidence).
            // Only adopt the outcome entropy when it is an improvement; it must never claim MORE
            // uncertainty than the evidence-signal measurement already established.
            if(candidates.Count>1)
            {
                var outcomeEntropy=ComputeCompetitionOutcomeEntropy(candidates);
                if(outcomeEntropy.EligibleBranchCount>1&&outcomeEntropy.NormalizedEntropy<finalEntropy.NormalizedEntropy)
                    finalEntropy=outcomeEntropy;
            }
            // V2.1 evidence metrics: coverage = share of surviving branches supported by any evidence.
            var coveredBranches=survivorsFinal.Count(branch=>branch.EvidenceSupport>0);
            var evidenceCoverage=survivorsFinal.Length==0?0m:Math.Clamp((decimal)coveredBranches/survivorsFinal.Length,0,1);
            // V2.5 Decision Evidence Coverage: measured only over the branches that participated in the
            // final Candidate × Branch competition — the dimensions the ANSWER actually rests on.
            // NOTE (verified V2.8.6): a candidate BranchScore is NOT evidence coverage. Branch scores come
            // from the LLM competition and exist for every dimension; EvidenceSupport counts branches
            // backed by RETRIEVED external evidence. All five dimensions scored with 60% coverage means
            // two dimensions were scored from model knowledge without retrieval backing — intentionally
            // reported lower, never inflated to match the score matrix.
            var decisionBranchIds=candidates.SelectMany(candidate=>candidate.BranchScores.Select(score=>score.BranchDisplayName)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var decisionBranches=survivorsFinal.Where(branch=>decisionBranchIds.Contains(branch.DisplayName)).ToArray();
            var decisionEvidenceCoverage=decisionBranches.Length==0?evidenceCoverage:Math.Clamp((decimal)decisionBranches.Count(branch=>branch.EvidenceSupport>0)/decisionBranches.Length,0,1);
            // V2.6 Candidate Stability: append the FINAL competition ordering as the last snapshot, then
            // measure deterministically how much the ranking moved across snapshots. Stable rankings under
            // added evidence mean additional evidence is not changing the answer — a convergence signal.
            var finalOrdering=candidates.Where(candidate=>!candidate.IsConstraintViolation).OrderBy(candidate=>candidate.RankNumber).Select(candidate=>candidate.DisplayName).ToArray();
            if(finalOrdering.Length>0)roundRankings.Add(finalOrdering);
            var(winnerStability,topKStability)=ComputeRankingStability(roundRankings);
            // V2.6 Decision Confidence: confidence in the RANKING DECISION itself — winner quality,
            // winner-vs-runner-up separation, evidence confidence behind the winner, decision-dimension
            // coverage, and ranking stability. NOT dominated by hierarchy-wide coverage.
            var topCandidates=candidates.Where(candidate=>!candidate.IsConstraintViolation).OrderBy(candidate=>candidate.RankNumber).ToArray();
            decimal? decisionConfidence=null;
            if(topCandidates.Length>0)
            {
                var winner=topCandidates[0];
                var separation=topCandidates.Length<2?1m:Math.Clamp((winner.CompositeScore-topCandidates[1].CompositeScore)/Math.Max(winner.CompositeScore,.0001m),0,1);
                decisionConfidence=Math.Clamp(.35m*winner.QualityScore+.25m*winner.EvidenceConfidence+.15m*separation+.15m*(winnerStability??1m)+.10m*decisionEvidenceCoverage,0,1);
                // V2.6 calibration: when a Candidate Competition produced the answer, the reported final
                // confidence must reflect the quality of THAT decision, not hierarchy-wide coverage. This
                // fixes the "80% decision coverage / 20% confidence" incoherence.
                aggregateConfidence=decisionConfidence.Value;
            }
            // Phase 2a Challenge-the-Winner (WATCH MODE): when enabled and the leader-vs-runner-up
            // composite margin is thin, evidence coverage is weak, or the ranking failed to stabilize,
            // one adversarial LLM assessment argues AGAINST the leader and records its verdict for audit.
            // Default OFF. NEVER changes the winner, ranking, confidence, clarification behavior, or
            // answer — the outcome is diagnostic data only.
            // Batch-inference overlap: the verdict feeds nothing downstream except the response DTO and
            // its audit row, so the call is started here and awaited just before the response is built,
            // overlapping the deterministic clarification/answer-locking work instead of blocking it.
            WideChallengeOutcomeDto? challengeOutcome=null;
            Task<WideChallengeOutcomeDto?>? challengeTask=null;
            if(configuration.EnableChallengeRound&&topCandidates.Length>1)
            {
                var challengeMargin=Math.Clamp((topCandidates[0].CompositeScore-topCandidates[1].CompositeScore)/Math.Max(topCandidates[0].CompositeScore,.0001m),0,1);
                var lowEvidenceCoverage=decisionEvidenceCoverage<.50m;
                var unstableWinner=winnerStability is <=.05m;
                if(challengeMargin<configuration.ChallengeMarginThreshold||lowEvidenceCoverage||unstableWinner)
                    challengeTask=ChallengeWinnerAndPersistAsync(request,configuration,executionId,topCandidates[0],topCandidates[1],challengeMargin,externalKnowledge,cancellationToken);
            }
            // V2.8 Clarification Gate, upgraded to V2.8.4 Clarification Intelligence.
            // Intent Gap classifier: unresolved uncertainty is an EVIDENCE gap (POLOXI doesn't know the
            // world — retrieve) or an INTENT gap (POLOXI knows the possibilities but not which one the
            // user means — ask). The gate fires only on an intent gap: multiple distinct candidates,
            // low decision confidence, unstable winner, thin margin, AND retrieval stalled (no more
            // information rounds available or actual information gain at/below the minimum). More
            // retrieval cannot close an intent gap — only the user can.
            string? clarificationQuestion=null;string? clarificationTarget=null;IReadOnlyCollection<string> clarificationOptions=[];
            IReadOnlyCollection<WideClarificationOptionDto> clarificationOptionItems=[];
            decimal? intentEntropy=null;decimal? bestClarificationValueOut=null;
            // V2.8.4 Intent Entropy: normalized Shannon entropy over the top candidates' composite
            // scores — the measurable "which one does the USER mean?" uncertainty. Computed on every
            // run (not only when the gate fires) so Clarification Gain = before − after is diffable
            // across the two executions of a clarification round.
            var intentCandidates=topCandidates.Take(4).Where(candidate=>candidate.CompositeScore>0).ToArray();
            if(intentCandidates.Length>1)
            {
                var total=intentCandidates.Sum(candidate=>candidate.CompositeScore);
                var entropySum=0d;
                foreach(var candidate in intentCandidates)
                {
                    var probability=(double)(candidate.CompositeScore/total);
                    entropySum-=probability*Math.Log2(probability);
                }
                intentEntropy=Math.Clamp((decimal)(entropySum/Math.Log2(intentCandidates.Length)),0,1);
            }
            else if(intentCandidates.Length==1)intentEntropy=0m;
            // V2.8.5 Clarification Gain: prior intent entropy (carried from the execution that ASKED)
            // minus this execution's intent entropy — the MEASURED uncertainty reduction the user's
            // answer produced. Persisted for calibration: which clarification targets actually work.
            decimal? clarificationGain=null;
            if(!string.IsNullOrWhiteSpace(request.ClarificationAnswer)&&request.PriorIntentEntropy is not null&&intentEntropy is not null)
                clarificationGain=Math.Clamp(request.PriorIntentEntropy.Value-intentEntropy.Value,-1,1);
            // V2.8.5 multi-round stop rules: POLOXI may ask again after an answer, but ONLY when (a) the
            // round cap is not exhausted and (b) the PREVIOUS answer measurably reduced intent entropy
            // by at least the configured floor — clarification must converge, never loop. When either
            // rule fails, POLOXI answers with the best available candidate instead of asking again.
            var clarificationRoundBudgetAvailable=request.ClarificationRound<configuration.MaximumClarificationRounds;
            var previousAnswerHelped=string.IsNullOrWhiteSpace(request.ClarificationAnswer)
                ||(clarificationGain is not null&&clarificationGain.Value>=configuration.MinimumClarificationGain);
            // V2.8.6 Uncertainty Router: low confidence + instability is NOT automatically an intent gap.
            //   EVIDENCE GAP    → retrieve (handled upstream by Information Value rounds).
            //   INTENT GAP      → ask (candidates are semantically DISTINCT interpretations — "which
            //                     Mercury?" — the identity discriminator is missing from the query).
            //   DECISION UNCERTAINTY → rank + disclose (candidates are legitimately close on SHARED,
            //                     user-defined criteria — "best city for a family" — asking is wrong).
            // Deterministic, zero-LLM signal: the semantic type of the branches the decision rests on.
            // ALTERNATIVE branches are mutually exclusive interpretations (identity competition → intent
            // gap); DIMENSION branches are jointly valid evaluation criteria (close scores → decision
            // uncertainty). The gate may only fire when the decision predominantly rests on ALTERNATIVEs.
            var decisionBranchTypes=topCandidates.Take(4)
                .SelectMany(candidate=>candidate.BranchScores.Select(score=>score.BranchDisplayName))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name=>survivorsFinal.FirstOrDefault(branch=>string.Equals(branch.DisplayName,name,StringComparison.OrdinalIgnoreCase))?.SemanticTypeCode)
                .Where(type=>type is not null)
                .ToArray();
            var alternativeShare=decisionBranchTypes.Length==0?0m:Math.Clamp((decimal)decisionBranchTypes.Count(type=>string.Equals(type,WideBranchSemanticTypes.Alternative,StringComparison.OrdinalIgnoreCase))/decisionBranchTypes.Length,0,1);
            var isIntentGap=alternativeShare>=.5m;
            if(configuration.EnableClarificationGate&&isIntentGap&&clarificationRoundBudgetAvailable&&previousAnswerHelped&&topCandidates.Length>1&&decisionConfidence is not null)
            {
                var winner=topCandidates[0];
                var margin=Math.Clamp((winner.CompositeScore-topCandidates[1].CompositeScore)/Math.Max(winner.CompositeScore,.0001m),0,1);
                // V2.8.4 retrieval-stalled test: asking is justified only when retrieving more cannot
                // help — information rounds exhausted, or the last measured gain fell to the floor.
                var retrievalStalled=informationRounds.Count>=effectiveInformationRounds
                    ||totalActualInformationGain<=configuration.MinimumActualInformationGain;
                // V2.8.1 Clarification Value (CV): what to ASK the user is NOT what to RETRIEVE (IV).
                // Retrieval IV drops to ~0 once POLOXI has learned a dimension — which is precisely when
                // that dimension becomes the BEST question: POLOXI knows Candidate A is aerospace and
                // Candidate B is fintech; only the user knows which one they mean. Deterministic CV per
                // dimension = CandidateSeparation (max−min branch evidence score across the top
                // candidates — discrimination power) × Answerability (mean score — how well the
                // candidates are characterized on that dimension, hence how recognizable the options
                // are to the user). Falls back to the highest unresolved retrieval-IV target only when
                // no dimension separates the candidates. Zero-LLM.
                var comparisonCandidates=topCandidates.Take(4).ToArray();
                string? clarificationValueTarget=null;var bestClarificationValue=0m;
                var dimensionNames=comparisonCandidates.SelectMany(candidate=>candidate.BranchScores.Select(score=>score.BranchDisplayName)).Distinct(StringComparer.OrdinalIgnoreCase);
                // V2.8.5 full 5-factor CV — all deterministic, zero-LLM:
                //   Separation:       max−min evidence score across candidates (discrimination power).
                //   Answerability:    mean evidence score (how well candidates are characterized).
                //   UserAnswerability: share of candidates scored on the dimension — the user can only
                //                      recognize an option that POLOXI could describe for every candidate.
                //   IntentRelevance:  dimension overlaps the query contract's ambiguous concepts (the
                //                      user's OWN words) → full weight; otherwise a discounted baseline.
                //   AnswerSimplicity: fewer competing options on the dimension → simpler question.
                var ambiguousConcepts=queryContract?.AmbiguousConcepts??[];
                foreach(var dimensionName in dimensionNames)
                {
                    var scores=comparisonCandidates
                        .SelectMany(candidate=>candidate.BranchScores.Where(score=>string.Equals(score.BranchDisplayName,dimensionName,StringComparison.OrdinalIgnoreCase)).Select(score=>score.EvidenceScore))
                        .ToArray();
                    if(scores.Length<2)continue;
                    var separation=scores.Max()-scores.Min();
                    var answerability=scores.Average();
                    var userAnswerability=Math.Clamp((decimal)scores.Length/comparisonCandidates.Length,0,1);
                    var intentRelevance=ambiguousConcepts.Any(concept=>dimensionName.Contains(concept,StringComparison.OrdinalIgnoreCase)||concept.Contains(dimensionName,StringComparison.OrdinalIgnoreCase))?1m:.70m;
                    var answerSimplicity=Math.Clamp(1m-.10m*(scores.Length-2),.50m,1m);
                    var clarificationValue=separation*answerability*userAnswerability*intentRelevance*answerSimplicity;
                    if(clarificationValue>bestClarificationValue){bestClarificationValue=clarificationValue;clarificationValueTarget=dimensionName;}
                }
                var unresolvedTarget=informationRounds.SelectMany(round=>round.Targets)
                    .Where(target=>!string.IsNullOrWhiteSpace(target.BranchDisplayName))
                    .OrderByDescending(target=>!target.WasSelected).ThenByDescending(target=>target.AdjustedInformationValue)
                    .FirstOrDefault();
                var selectedTarget=clarificationValueTarget??unresolvedTarget?.BranchDisplayName;
                if(decisionConfidence.Value<configuration.ClarificationConfidenceThreshold
                    &&(winnerStability??1m)<configuration.ClarificationWinnerStabilityThreshold
                    &&margin<configuration.ClarificationMarginThreshold
                    &&retrievalStalled
                    &&selectedTarget is not null)
                {
                    clarificationTarget=selectedTarget;
                    bestClarificationValueOut=bestClarificationValue;
                    // V2.8.4 recognition over recall: the user searching a bare name often does not
                    // recognize legal names — options lead with the evidence-backed DESCRIPTION and
                    // keep the name as attribution, plus an OTHER escape hatch. POLOXI already did the
                    // research; the user only needs to recognize, not recall. Deterministic, zero-LLM.
                    // V3.2.1: Label (shown) and Value (submitted) are separated so the continuation
                    // constraint stays a concise candidate name instead of a full descriptive sentence,
                    // keeping Stage 0 contract extraction clean on the re-run.
                    var optionItems=comparisonCandidates.Where(candidate=>!candidate.IsConstraintViolation)
                        .Select((candidate,index)=>new WideClarificationOptionDto($"OPTION_{index+1}",
                            string.IsNullOrWhiteSpace(candidate.Detail)?candidate.DisplayName:$"{TrimDescription(candidate.Detail)} ({candidate.DisplayName})",
                            candidate.DisplayName))
                        .ToList();
                    // OTHER submits a real exclusion constraint (not its display label), so the re-run
                    // widens away from the rejected candidates instead of appending a nonsense filter.
                    optionItems.Add(new("OTHER","Something else — none of these match","none of the previously suggested candidates; consider other possibilities"));
                    clarificationOptionItems=optionItems;
                    clarificationOptions=optionItems.Select(option=>option.Label).ToArray();
                    // V3.2.1 connected question: restate the user's own query and translate the internal
                    // dimension name into plain terms so the follow-up visibly continues the same search.
                    clarificationQuestion=$"Your search \u201C{request.Query}\u201D matches multiple plausible answers, and the available evidence cannot determine which one you mean \u2014 they differ most on {clarificationTarget}. Which sounds like the one you're looking for?";
                    answerStatus="USER_CLARIFICATION_REQUIRED";
                    terminationReason="USER_CLARIFICATION_REQUIRED";
                }
            }
            if(queryContract?.RequiresClarification==true&&answerStatus!="USER_CLARIFICATION_REQUIRED")
            {
                clarificationQuestion=contractClarificationQuestion;
                clarificationTarget=contractClarificationTarget;
                clarificationOptions=contractClarificationOptions;
                clarificationOptionItems=contractClarificationOptionItems;
            }
            await wideRepository.UpdateWideExecutionContractAsync(request.TenantId,request.UserId,executionId,queryContract is null?null:JsonSerializer.Serialize(queryContract,JsonOptions),evidenceCoverage,externalKnowledge.Count,relevantEvidence.Length,candidates.Count,cancellationToken);
            // V2.9 Answer Composer: derive the presentation contract deterministically from the final
            // Candidate × Branch outcome — zero-LLM, computed AFTER the gate so response mode reflects it.
            var answerContext=ComposeAnswerContext(answerStatus,topCandidates,queryContract,decisionConfidence,winnerStability,decisionEvidenceCoverage,isIntentGap,answer.CandidateInsights,outputContract,allBranches);
            // V2.2: persist execution-level entropy summary and information-round counters (fail-soft).
            try{await wideRepository.UpdateWideExecutionEntropyAsync(request.TenantId,request.UserId,new(executionId,initialEntropy.Entropy,finalEntropy.Entropy,initialEntropy.NormalizedEntropy,finalEntropy.NormalizedEntropy,totalActualInformationGain,informationRounds.Count,informationTargetCount,informationRetrievalCount){EntropyBasisCode=finalEntropy.EntropyBasisCode,DecisionConfidence=decisionConfidence,ClarificationTarget=clarificationTarget,ClarificationQuestion=clarificationQuestion,IntentEntropy=intentEntropy,PriorIntentEntropy=request.PriorIntentEntropy,ClarificationGain=clarificationGain,ClarificationRound=request.ClarificationRound},cancellationToken);}catch{/* diagnostics only; never blocks the answer */}
            var ambiguityGroups=BuildAmbiguityGroups(survivorsFinal,interpretiveResults,candidates,relevantEvidence,externalKnowledge,queryContract);
            // V3.16 POLOXI Full Answer Composer: POLOXI owns the final structure. Grouped ambiguity
            // answers outrank winner-bound prose; ranking locks apply only when ranking is the right task.
            var finalAnswerText=BuildPoloxiFullAnswer(answer.Answer,queryContract,ambiguityGroups,topCandidates,finalEntropy,decisionConfidence,winnerStability,topKStability,decisionEvidenceCoverage,answerStatus,allBranches);
            // V3.17 Deliverable Synthesis: for compute/adjudicate (RESOLUTION) answers and no-candidate
            // fallbacks, assemble a deterministic structured deliverable (determinacy verdict, best-supported
            // reason, blocking inputs, citations) from state already computed by the pipeline - zero extra
            // LLM calls. Fail-soft: any failure leaves the deliverable null and the prose answer unchanged.
            WideResolutionDeliverableDto? resolutionDeliverable=null;
            if(configuration.EnableDeliverableSynthesis&&answerStatus!="USER_CLARIFICATION_REQUIRED"&&ShouldSynthesizeDeliverable(configuration,queryContract,ambiguityGroups,topCandidates))
            {
                try
                {
                    resolutionDeliverable=BuildResolutionDeliverable(request,configuration,queryContract,ambiguityGroups,relevantEvidence,externalKnowledge,decisionConfidence,decisionEvidenceCoverage,finalEntropy,topCandidates,interpretiveResults);
                    // V3.18 Resolution Deepening (R+1 Decisive Sub-Resolution): a bounded, RESOLUTION-only
                    // second pass. Fires ONLY on a strict conjunction (flag on, RESOLUTION answer, winner
                    // barely separated, and the surviving proposition bundles multiple decisive conditions).
                    // Fail-soft and non-destructive: it only annotates DecisiveConditions; it never changes
                    // the winner, ranking, confidence, or existing deliverable outcome.
                    if(resolutionDeliverable is not null&&configuration.EnableResolutionDeepening&&string.Equals(queryContract?.AnswerKind,AnswerKindResolution,StringComparison.OrdinalIgnoreCase))
                    {
                        var decisiveConditions=BuildResolutionDeepening(configuration,resolutionDeliverable,topCandidates,interpretiveResults,decisionEvidenceCoverage);
                        if(decisiveConditions.Count>0)resolutionDeliverable=resolutionDeliverable with{DecisiveConditions=decisiveConditions};
                    }
                    if(resolutionDeliverable is not null)finalAnswerText=BuildResolutionFullAnswer(resolutionDeliverable,finalAnswerText);
                }
                catch{/* synthesis is advisory; never blocks the answer */}
            }
            // Join the overlapped challenge verdict (fail-soft: null on provider failure) so the
            // response DTO and audit row are identical to the previous sequential behavior.
            if(challengeTask is not null)challengeOutcome=await challengeTask;
            // POLOXI ABV (advisory): only on responsibly-answered runs, never on the clarification gate.
            // The InterpretationComposite is projected from THIS execution's already-computed state
            // (query contract + candidate branch scores) — no second ambiguity pass, no duplicate LLM
            // cost. ABV issues exactly one taxonomy-bounded intent call, so it is folded into llmCalls
            // and the execution duration below. Fail-soft: any failure leaves AbvAction null.
            WideAbvActionDto? abvAction=null;
            MarkPhase("SYNTHESIS");
            if(configuration.EnableAbv)
            {
                // ABV runs on every responsibly-produced run, including clarification-required runs:
                // the top-ranked meaning is treated as the provisional decision so an actual Action
                // Business Plan is always surfaced for review. Fail-soft: any failure leaves it null.
                // DB-gated (Intelligence.SearchWide.EnableAbv, default false; see migration 0203).
                var abvComposite=BuildAbvComposite(request,queryContract,candidates,ambiguityGroups,decisionConfidence);
                if(abvComposite is not null)
                {
                    llmCalls++;
                    abvAction=await ResolveAbvActionAsync(request,configuration,abvComposite,cancellationToken);
                }
            }
            // Legal Answer Composer (PRESENTATION ONLY, legal context + POLOXI engine). Runs AFTER POLOXI
            // has decided; one fail-soft LLM call renders the decision as senior-attorney prose, gated by a
            // deterministic output guard. Never on the clarification gate. Any failure/guard rejection
            // leaves LegalAnswer null and the standard POLOXI answer stands — POLOXI Core is untouched.
            WideLegalAnswerDto? legalAnswer=null;
            if(string.Equals(request.ContextCode?.Trim(),WideSearchContexts.Legal,StringComparison.OrdinalIgnoreCase)&&answerStatus!="USER_CLARIFICATION_REQUIRED"&&!string.IsNullOrWhiteSpace(finalAnswerText))
            {
                llmCalls++;
                legalAnswer=await ComposeLegalAnswerAsync(request,configuration,finalAnswerText,answerContext?.WinnerDisplayName,resolutionDeliverable,externalKnowledge,interpretiveResults,decisionConfidence,decisionEvidenceCoverage,evidenceCoverage,finalEntropy,candidates,relevantEvidence,cancellationToken);
            }
            // Candidate Landscape Narrative Composer (PRESENTATION ONLY, legal context + POLOXI engine).
            // One fail-soft LLM call explains the WHOLE candidate competition and produces a per-candidate
            // narrative. Never on the clarification gate; any failure leaves CandidateLandscape null and the
            // standard POLOXI candidate cards stand \u2014 POLOXI Core ranking/scoring is untouched.
            WideCandidateLandscapeDto? candidateLandscape=null;
            if(string.Equals(request.ContextCode?.Trim(),WideSearchContexts.Legal,StringComparison.OrdinalIgnoreCase)&&answerStatus!="USER_CLARIFICATION_REQUIRED")
            {
                // Narrative source: the authoritative scored candidates when candidate competition produced
                // them. On a BLOCKED / interpretation-only run no candidate cleared scoring, so compose the
                // per-candidate narrative over the SAME proposed outcomes the Overview cards render (the
                // normalized registration-plan candidates, by identity), and only if none exist fall back to
                // the top-level (L1) competing outcome branches. Presentation-only: identities, confidence,
                // and interpretation all come from persisted candidates/branches; nothing is re-ranked,
                // re-scored, or fabricated.
                var landscapeCandidates=candidates.Count>0
                    ?candidates
                    :BuildProposedLandscapeCandidates() is {Count:>0} proposed
                        ?proposed
                        :BuildFallbackLandscapeCandidates(survivorsFinal);
                if(landscapeCandidates.Count>0)
                {
                    // One metered call per shard (migration 0462); 0 shard size = single call. The full-narrative
                    // cap (migration 0494) first trims the AUTHORED set to the top-N ranked candidates, so the
                    // shard math (and metered call count) is computed over the authored set, not the whole set.
                    var authoredCount=configuration.LandscapeFullNarrativeTopN>0&&landscapeCandidates.Count>configuration.LandscapeFullNarrativeTopN
                        ?configuration.LandscapeFullNarrativeTopN
                        :landscapeCandidates.Count;
                    llmCalls+=configuration.LandscapeShardSize>0&&authoredCount>configuration.LandscapeShardSize
                        ?(authoredCount+configuration.LandscapeShardSize-1)/configuration.LandscapeShardSize
                        :1;
                    candidateLandscape=await ComposeCandidateLandscapeAsync(request,executionId.ToString(),landscapeCandidates,answerContext?.WinnerDisplayName,answerStatus,decisionConfidence,finalEntropy,relevantEvidence,externalKnowledge,interpretiveResults,configuration.LandscapeShardSize,configuration.LandscapeFullNarrativeTopN,cancellationToken);
                }
            }
            if(System.Threading.Volatile.Read(ref _matterPromptIncomplete)!=0)
                throw new ValidationException("MATTER_CONTEXT_INCOMPLETE: at least one matter-aware model request was not dispatched because the complete snapshot did not fit. Reduce the matter context or adjust the stage budget before retrying.");
            timer.Stop();
            if(l3CoverageIncomplete)terminationReason="L3_COVERAGE_INCOMPLETE";
            await wideRepository.CompleteWideExecutionAsync(request.TenantId,request.UserId,executionId,answerStatus,terminationReason,depth,llmCalls,aggregateConfidence,answer.VerificationCode,finalAnswerText,timer.ElapsedMilliseconds,cancellationToken);
            // POLOXI computation-details for the Candidate Competition tab. DB-backed (Core.ConfigurationSetting);
            // fail-soft so a config read error never blocks the answer \u2014 the UI simply omits the details tile.
            WidePoloxiComputationDetailsDto? poloxiComputationDetails=null;
            try{poloxiComputationDetails=await wideRepository.GetPoloxiComputationDetailsAsync(request.TenantId,cancellationToken);}
            catch(Exception ex){logger.LogWarning(ex,"Failed to load POLOXI computation details for tenant {TenantId}.",request.TenantId);}
            // Capture the ACTUAL run artifacts the Factor Inventory links to (admitted matter-fact evidence
            // and proposed legal authorities). Both already cleared their own admission/identity gates upstream,
            // so the inventory only references them — it never re-admits or fabricates them.
            _factorInventoryAdmittedEvidence=corpusDocumentEvidence.Count>0
                ? corpusDocumentEvidence.Concat(matterFactEvidenceAdmitted).ToArray()
                : matterFactEvidenceAdmitted;
            _factorInventoryProposedAuthorities=MapProposedLegalAuthorities(proposedLegalAuthorities,externalKnowledge);
            // Load PREVIOUSLY-persisted Decision Channel contributions (all channels incl. Human Intelligence)
            // for this matter so the Factor Inventory can attach ACTUAL CHANNEL reference chips. Fail-soft and
            // additive: a missing repo/matter or any read error simply yields no channel chips and never
            // affects the primary response. Same-run contributions persist later (IngestChannelContributionsAsync),
            // so only prior runs' contributions are visible here — by design.
            _factorInventoryChannelContributions=[];
            if(channelContributionRepository is not null && (request.DecisionMatterId??request.MatterId) is {} factorChannelMatterId && factorChannelMatterId!=Guid.Empty)
            {
                try{_factorInventoryChannelContributions=[..await channelContributionRepository.GetContributionsForMatterAsync(request.TenantId,factorChannelMatterId,cancellationToken)];}
                catch(Exception ex){logger.LogWarning(ex,"Failed to load channel contributions for Factor Inventory (matter {MatterId}); channel chips omitted.",factorChannelMatterId);}
            }
            // Close the phase-timing collector so the final bucket is recorded, then surface the coarse
            // wall-clock phase breakdown on the response. Combined with AI.Legal_Execution LLM timings this
            // makes the previously-invisible non-LLM retrieval/ranking/ARL time measurable per run.
            FinalizePhaseTimings();
            var response=new WideSearchResponse(executionId,request.Query,answerStatus,terminationReason,depth,llmCalls,aggregateConfidence,answer.VerificationCode,finalAnswerText,allBranches.Select(ToDto).ToArray(),relevantEvidence,answer.SuggestedActions.Select(action=>new WideActionSuggestionDto(action.DisplayName,action.NavigationRoute,action.Rationale)).ToArray(),timer.ElapsedMilliseconds){ExternalReferences=MapExternalReferences(answer),InterpretiveResults=interpretiveResults,ExternalKnowledge=externalKnowledge,ProposedLegalAuthorities=MapProposedLegalAuthorities(proposedLegalAuthorities,externalKnowledge),QueryContract=queryContract,
            StageTimings=[.._phaseTimings],
            DomainPackL3Coverage=BuildL3CoverageManifest(),
            Candidates=candidates,AmbiguityGroups=ambiguityGroups,EvidenceCoverage=evidenceCoverage,DecisionEvidenceCoverage=decisionEvidenceCoverage,ExternalEvidenceCount=externalKnowledge.Count,EnterpriseEvidenceCount=relevantEvidence.Length,
            InitialEntropy=initialEntropy.Entropy,FinalEntropy=finalEntropy.Entropy,InitialNormalizedEntropy=initialEntropy.NormalizedEntropy,FinalNormalizedEntropy=finalEntropy.NormalizedEntropy,TotalActualInformationGain=totalActualInformationGain,EntropyBasisCode=finalEntropy.EntropyBasisCode,InformationRounds=informationRounds,
            WinnerStability=winnerStability,TopKStability=topKStability,DecisionConfidence=decisionConfidence,ChallengeOutcome=challengeOutcome,
            ClarificationQuestion=clarificationQuestion,ClarificationTarget=clarificationTarget,ClarificationOptions=clarificationOptions,
            ClarificationOptionItems=clarificationOptionItems,IntentEntropy=intentEntropy,BestClarificationValue=bestClarificationValueOut,
            ClarificationGain=clarificationGain,ClarificationRound=request.ClarificationRound,AnswerContext=answerContext,
            NarrowingIterations=narrowingIterations,FinalNarrowingTrend=narrowingIterations.Count>0?narrowingIterations[^1].TrendCode:null,
            AbvAction=abvAction,ResolutionDeliverable=resolutionDeliverable,LegalAnswer=legalAnswer,CandidateLandscape=candidateLandscape,MatterContext=BuildMatterContextDiagnostic(),MatterIntegrity=_matterIntegrity,DomainPackConceptCoverage=_domainPackConceptCoverage,PropositionProvenancePersistenceFailed=_propositionProvenancePersistenceFailed,DecisionInspector=BuildDecisionInspector(queryContract?.AnswerKind,interpretiveResults,candidates),PoloxiComputationDetails=poloxiComputationDetails};
            response=response with{CompetingOutcomeComparisons=CompetingOutcomeComparisonProjector.Project(response)};
            if(response.CandidateLandscape is { } landscape)
            {
                var leaders=candidates.GroupBy(c=>c.DecisionContractCode?.Trim()??string.Empty,StringComparer.OrdinalIgnoreCase)
                    .Select(g=>g.OrderBy(c=>c.IsConstraintViolation).ThenBy(c=>c.RankNumber).ThenByDescending(c=>c.CompositeScore).First())
                    .Where(c=>!c.IsConstraintViolation).ToArray();
                response=response with{CandidateLandscape=landscape with{Candidates=landscape.Candidates.Select(n=>
                {
                    var matches=candidates.Where(c=>string.Equals(c.DisplayName,n.CandidateName,StringComparison.OrdinalIgnoreCase)).ToArray();
                    if(matches.Length!=1||candidates.Count(c=>string.Equals(c.DisplayName,n.CandidateName,StringComparison.OrdinalIgnoreCase))!=1)return n;
                    var leader=matches[0];
                    var factors=CompetingOutcomeComparisonProjector.ProjectCandidate(leader,candidates,response.DecisionInspector?.FactorInventory);
                    var detail=CompetingOutcomeComparisonProjector.ExplainCandidate(leader,factors);
                    var full=n.FullAnalysis??new WideCandidateFullAnalysisNarrativeDto(null,null,null,null,null,null,null,null,null,null,null);
                    var challenge=CandidateChallengeProjector.Project(leader,candidates,response.DecisionInspector?.FactorInventory);
                    return n with{FullAnalysis=full with
                    {
                        WhyCurrentPosition=leaders.Any(c=>c.WideCandidateId==leader.WideCandidateId)?(string.IsNullOrWhiteSpace(full.WhyCurrentPosition)?detail:full.WhyCurrentPosition+"\n\nComplete saved-factor analysis\n"+detail):full.WhyCurrentPosition,
                        StrongestCaseAgainst=string.IsNullOrWhiteSpace(full.StrongestCaseAgainst)?challenge.Counterargument:full.StrongestCaseAgainst+"\n\nSaved candidate-specific conditions\n"+challenge.Counterargument,
                        NextBestInformation=string.IsNullOrWhiteSpace(full.NextBestInformation)?challenge.RankingSensitiveEvidence:full.NextBestInformation+"\n\nRanking-relevant evidence obligations\n"+challenge.RankingSensitiveEvidence,
                        WhatCouldChangePosition=string.IsNullOrWhiteSpace(full.WhatCouldChangePosition)?challenge.FlipPointUnavailableReason:full.WhatCouldChangePosition+"\n\nFlip-point calculation status\n"+challenge.FlipPointUnavailableReason
                    }};
                }).ToArray()}};
            }
            // Real-time cockpit feed: final, authoritative snapshot. Reconcile the KPI counters with the
            // completed response so the console lands on the true values and drops the provisional label.
            _progressCompetingOutcomes=candidates.Count>0?candidates.Count:_progressCompetingOutcomes;
            _progressIdentifiedFactors=response.DecisionInspector?.FactorInventory?.Factors?.Count??_progressIdentifiedFactors;
            _progressAdmittedEvidence=relevantEvidence.Length;
            var finalReadiness=answerStatus=="USER_CLARIFICATION_REQUIRED"?"Clarification needed":_matterIntegrity?.RequiresReview==true||_propositionProvenancePersistenceFailed?"Provisional":decisionConfidence>=configuration.TargetConfidence?"Established":"Provisional";
            await PublishProgressAsync("COMPLETED",finalReadiness,false,"Decision complete",cancellationToken);
            // Authoritative hierarchy lineage: when this accepted run carries a Decision Contract context,
            // persist it as an immutable Legal_HierarchyExecution. Context-gated and fully fail-soft — a
            // standalone/diagnostic run records nothing and a recording failure never affects the response.
            var persistedHierarchyId=await RecordAcceptedHierarchyAsync(request.TenantId,request.UserId,request.DecisionMatterId??request.MatterId,request.DecisionContractId,request.DecisionContractVersion,answerStatus,response.Branches,response.ModelCodeUsed,executionId.ToString("N"),cancellationToken);
            // Run the Decision Channels (Document Evidence, Legal Authority, …) against the freshly persisted
            // hierarchy so their verified contributions exist for the matter. Fully fail-soft and context-gated:
            // no hierarchy / no orchestrator / no matter simply skips, and any failure never affects the response.
            await IngestChannelContributionsAsync(request.TenantId,request.UserId,request.DecisionMatterId??request.MatterId,persistedHierarchyId,cancellationToken);
            return response;
        }
        catch(Exception fault)
        {
            timer.Stop();
            if(System.Threading.Volatile.Read(ref _matterPromptIncomplete)!=0)terminationReason="MATTER_CONTEXT_INCOMPLETE";
            if(fault is not OperationCanceledException||!cancellationToken.IsCancellationRequested)
                await errorLog.LogAsync("IntelligenceWide2Service",fault,"SearchDynamicAsync",correlationId:request.CorrelationId,contextJson:$"{{\"executionId\":\"{executionId}\",\"terminationReason\":\"{terminationReason}\",\"depth\":{depth},\"llmCalls\":{llmCalls}}}",cancellationToken:CancellationToken.None);
            await wideRepository.CompleteWideExecutionAsync(request.TenantId,request.UserId,executionId,"FAILED",terminationReason,depth,llmCalls,aggregateConfidence,"NONE",null,timer.ElapsedMilliseconds,cancellationToken);
            throw;
        }
    }

    // POLOXI ABV (Actionable Business Value) advisory stage. Feeds a CONVERGED composite — projected
    // from this execution's existing state, never a second ambiguity pass — into the ABV engine.
    // Fail-soft: any failure (rejected intent, provider error) returns null so the delivered answer is
    // never affected. The LLM proposes intent only; impact/urgency/owner/action resolve
    // deterministically from the database-backed Domain Pack with provenance.
    private async Task<WideAbvActionDto?> ResolveAbvActionAsync(WideSearchRequest request,WideConfiguration configuration,InterpretationComposite composite,CancellationToken cancellationToken)
    {
        try
        {
            var correlationId=string.IsNullOrWhiteSpace(request.CorrelationId)?$"abv:{Guid.NewGuid():N}":request.CorrelationId;
            var outcome=await abvEngine.ResolveAsync(new(request.TenantId,request.UserId,null,composite,correlationId){ModelCode=MechanicalModel(configuration,request)},cancellationToken);
            return MapAbv(outcome);
        }
        catch(Exception)when(!cancellationToken.IsCancellationRequested)
        {
            // Advisory only: never surface ABV failures to the user-facing answer. Cancellation still propagates.
            return null;
        }
    }

    // Projects an InterpretationComposite from THIS wide execution's already-computed reasoning state
    // instead of re-running the ambiguity engine (which would duplicate the entire discovery+validation
    // LLM pass). Decision dimensions come from the deterministic Candidate × Branch competition scores;
    // hard constraints and the objective come from the extracted query contract. Convergence mirrors the
    // pipeline's own confidence: a decisive, evidence-grounded ranking is a converged interpretation.
    private static InterpretationComposite? BuildAbvComposite(WideSearchRequest request,WideQueryContract? queryContract,IReadOnlyCollection<WideCandidateDto> candidates,IReadOnlyCollection<WideAmbiguityGroupDto> ambiguityGroups,decimal? decisionConfidence)
    {
        var ranked=candidates.Where(c=>!c.IsConstraintViolation).OrderBy(c=>c.RankNumber).ToArray();
        // Decision dimensions: aggregate each branch's evidence score across the surviving candidates,
        // normalized to 0..1 so ABV impact-tier derivation reads a comparable decision weight.
        var branchWeights=ranked
            .SelectMany(c=>c.BranchScores)
            .GroupBy(b=>b.BranchDisplayName,StringComparer.OrdinalIgnoreCase)
            .Select(g=>(Name:g.Key,Score:g.Average(b=>b.EvidenceScore)))
            .Where(x=>!string.IsNullOrWhiteSpace(x.Name))
            .ToArray();
        var maxScore=branchWeights.Length==0?0m:branchWeights.Max(x=>x.Score);
        var dimensions=branchWeights
            .Select((x,index)=>new ResolvedDimension($"dim-{index}",x.Name,SemanticRole.DecisionCriterion,PreferenceDirection.HigherIsBetter,x.Name,null,maxScore<=0m?0m:Math.Clamp(x.Score/maxScore,0m,1m)))
            .ToArray();
        // Ambiguity-first fallback: on a grouped/clarification run there is no single ranked winner, so
        // the winner-ranking candidate set is empty. Project the decision dimensions from the ambiguity
        // GROUPS instead (each possible meaning is a decision criterion weighted by its POLOXI confidence)
        // so ABV still surfaces an actual Action Business Plan for the leading interpretation.
        if(dimensions.Length==0)
        {
            var groups=ambiguityGroups
                .Where(g=>!string.IsNullOrWhiteSpace(g.DisplayName))
                .OrderByDescending(g=>g.Confidence)
                .ToArray();
            if(groups.Length==0)return null;
            var maxConfidence=groups.Max(g=>g.Confidence);
            dimensions=groups
                .Select((g,index)=>new ResolvedDimension($"dim-{index}",g.DisplayName,SemanticRole.DecisionCriterion,PreferenceDirection.HigherIsBetter,g.DisplayName,null,maxConfidence<=0m?0m:Math.Clamp(g.Confidence/maxConfidence,0m,1m)))
                .ToArray();
        }
        if(dimensions.Length==0)return null;
        var constraints=(queryContract?.HardConstraints??[])
            .Select((text,index)=>new ResolvedConstraint($"con-{index}",text,null))
            .ToArray();
        // Always treat the top-ranked meaning as the provisional decision so ABV surfaces an actual
        // Action Business Plan for review, even when the run is clarification-required or the ranking is
        // close. Governance still keeps every business value deterministic and provenance-tagged.
        var converged=true;
        return new()
        {
            Objective=string.IsNullOrWhiteSpace(request.Query)?"Wide search decision":request.Query.Trim(),
            Dimensions=dimensions,
            HardConstraints=constraints,
            Preferences=[],
            Interactions=[],
            Uncertainties=[],
            IsConverged=converged
        };
    }

    private static WideAbvActionDto MapAbv(AbvResolutionOutcome outcome)=>new(
        StatusCode:outcome.Status.ToString(),
        ActionabilityStatusCode:outcome.Actionability.Status.ToString(),
        ExecutionAllowed:outcome.Actionability.ExecutionAllowed,
        HumanApprovalRequired:outcome.Actionability.HumanApprovalRequired,
        IntentCode:outcome.Intent?.IntentCode,
        IntentName:outcome.Intent?.Name,
        IntentRationale:outcome.Intent?.Rationale,
        IntentSourceCode:outcome.Intent is null?null:outcome.Intent.Source.ToString(),
        ImpactTierCode:outcome.Impact is null?null:outcome.Impact.Tier.ToString(),
        MetricAtRisk:outcome.Impact?.MetricAtRisk,
        EstimatedExposure:outcome.Impact?.EstimatedExposure,
        ImpactSourceCode:outcome.Impact is null?null:outcome.Impact.Source.ToString(),
        PriorityCode:outcome.Urgency is null?null:outcome.Urgency.Priority.ToString(),
        SlaHours:outcome.Urgency?.SlaHours,
        UrgencyPolicyCode:outcome.Urgency?.PolicyCode,
        UrgencySourceCode:outcome.Urgency is null?null:outcome.Urgency.Source.ToString(),
        OwnerRole:outcome.ExecutionPath?.OwnerRole,
        OwnerSourceCode:outcome.ExecutionPath is null?null:outcome.ExecutionPath.Source.ToString(),
        ActionCode:outcome.ExecutionPath?.ActionCode,
        NextStep:outcome.ExecutionPath?.NextStep,
        ExecutionSourceCode:outcome.ExecutionPath is null?null:outcome.ExecutionPath.Source.ToString(),
        PlaybookCode:outcome.ExecutionPath?.PlaybookCode,
        FailureMessage:outcome.FailureMessage);

    // Legal Answer Composer output schema. Presentation-only structure; every field is prose the UI
    // renders directly. keyAuthorities entries must echo the supplied verified authorities.
    private const string LegalAnswerSchema="""
{
  "type": "object",
  "properties": {
    "conclusion": { "type": "string" },
    "analysis": { "type": "string" },
    "keyAuthorities": {
      "type": "array",
      "maxItems": 8,
      "items": {
        "type": "object",
        "properties": {
          "name": { "type": "string" },
          "relevance": { "type": "string" },
          "reference": { "type": ["string", "null"] },
          "linkedMatterPassage": { "type": ["string", "null"] }
        },
        "required": ["name", "relevance"],
        "additionalProperties": false
      }
    },
    "application": { "type": "string" },
    "counterargument": { "type": ["string", "null"] },
    "remainingUncertainty": { "type": ["string", "null"] },
    "decisiveMissingFact": { "type": ["string", "null"] },
    "bottomLine": { "type": "string" }
  },
  "required": ["conclusion", "analysis", "keyAuthorities", "application", "bottomLine"],
  "additionalProperties": false
}
""";

    // LLM proposal shape for the Legal Answer Composer (deserialized from LegalAnswerSchema).
    private sealed record LegalAnswerAuthorityProposal(string? Name,string? Relevance,string? Reference,string? LinkedMatterPassage=null);
    private sealed record LegalAnswerProposal(string? Conclusion,string? Analysis,IReadOnlyList<LegalAnswerAuthorityProposal>? KeyAuthorities,string? Application,string? Counterargument,string? RemainingUncertainty,string? DecisiveMissingFact,string? BottomLine);

    // Matches the immutable [AUTH-01] / [AUTH-12] token anchors the composer is instructed to assign to
    // each supplied verified authority. Used by post-validation to strip any dangling anchor the model
    // emitted that does not correspond to a supplied authority. [MISSING_AUTHORITY: ...] markers use a
    // different shape and are intentionally preserved.
    private static readonly System.Text.RegularExpressions.Regex AuthTokenAnchorRegex=
        new(@"\[AUTH-(\d{1,3})\]",System.Text.RegularExpressions.RegexOptions.Compiled|System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // Deterministically projects the matter's proposition ↔ document-evidence graph (the SAME linkage the
    // Evidence tab renders) into the Deep Citations composer context. Zero new reasoning: every row is read
    // verbatim from _matterEvidenceGraph, which was loaded once per run. For each atomic proposition it emits
    // the fact-state, confidence, decision-authoritative flag, and — for every supporting/contradicting/
    // contextualizing evidence edge — the exact document file + version, page, section path, dimension,
    // verification state, extraction confidence, the verbatim quoted passage, and the edge rationale. The
    // composer is instructed to cite these precise anchors (Document p.N · Section) rather than re-deriving
    // them. Returns empty for matter-less runs or when the graph produced no linked propositions.
    private string BuildPropositionEvidenceLinkageSection()
    {
        var graph=_matterEvidenceGraph;
        if(graph is null)return string.Empty;
        var propositions=graph.Propositions?.Where(p=>p.Support.Count>0).ToArray()??[];
        if(propositions.Length==0)return string.Empty;
        var evidenceById=graph.Evidence?.GroupBy(e=>e.LegalEvidenceItemId).ToDictionary(g=>g.Key,g=>g.First())
            ??new Dictionary<Guid,LegalEvidenceGraphItemDto>();
        var authoritative=propositions.Count(p=>p.IsDecisionAuthoritative);
        var builder=new StringBuilder();
        builder.Append("\nPROPOSITION ↔ DOCUMENT-EVIDENCE LINKAGE (DETERMINISTIC — derived from the uploaded corpus; each atomic proposition is linked to the EXACT extracted document evidence that supports, contradicts, or contextualizes it. Cite these precise source anchors — Document p.PAGE · Section — when the brief relies on a matter fact; quote ONLY from the verbatim passage text; never fabricate a page, section, or quote):\n");
        builder.Append("  SUMMARY: ").Append(propositions.Length).Append(" proposition(s) with document-evidence links · ")
            .Append(authoritative).Append(" decision-authoritative.\n");
        var propIndex=0;
        foreach(var prop in propositions
            .OrderByDescending(p=>p.IsDecisionAuthoritative).ThenByDescending(p=>p.Confidence??0m).Take(12))
        {
            propIndex++;
            builder.Append("  [P-").Append(propIndex.ToString("D2")).Append("] ")
                .Append('(').Append(prop.FactStateCode).Append(prop.IsDecisionAuthoritative?", AUTHORITATIVE":"").Append(')');
            if(prop.Confidence is {} pc)builder.Append(" | confidence=").Append(pc.ToString("P0"));
            builder.Append('\n');
            builder.Append("      PROPOSITION: ").Append(Truncate(prop.PropositionText,500)).Append('\n');
            foreach(var sup in prop.Support.Take(8))
            {
                evidenceById.TryGetValue(sup.LegalEvidenceItemId,out var ev);
                builder.Append("      • ").Append(sup.RelationshipTypeCode);
                if(ev is not null)
                {
                    if(!string.IsNullOrWhiteSpace(ev.DocumentFileName))
                    {
                        builder.Append(" | source=").Append(Truncate(ev.DocumentFileName,160));
                        if(ev.DocumentVersionNumber>0)builder.Append(" v").Append(ev.DocumentVersionNumber);
                    }
                    if(ev.PageNumber is {} page)builder.Append(" | p.").Append(page);
                    if(!string.IsNullOrWhiteSpace(ev.SectionPath))builder.Append(" | section=").Append(Truncate(ev.SectionPath,160));
                    if(!string.IsNullOrWhiteSpace(ev.DimensionCode))builder.Append(" | dimension=").Append(ev.DimensionCode);
                    if(!string.IsNullOrWhiteSpace(ev.EvidenceStateCode))builder.Append(" | state=").Append(ev.EvidenceStateCode);
                    if(ev.Confidence is {} ec)builder.Append(" | confidence=").Append(ec.ToString("P0"));
                    builder.Append('\n');
                    if(!string.IsNullOrWhiteSpace(ev.PassageText))
                        builder.Append("          QUOTE (verbatim): \"").Append(Truncate(ev.PassageText,500)).Append("\"\n");
                    else if(!string.IsNullOrWhiteSpace(ev.Summary))
                        builder.Append("          EVIDENCE: ").Append(Truncate(ev.Summary,400)).Append('\n');
                }
                else
                {
                    builder.Append(" | (evidence detail unavailable)\n");
                }
                if(!string.IsNullOrWhiteSpace(sup.AssessmentReason))
                    builder.Append("          RATIONALE: ").Append(Truncate(sup.AssessmentReason,300)).Append('\n');
            }
        }
        return builder.ToString();
    }

    // Builds the structured, closed-universe AUTHORITY TABLE plus the CONTROL RULES block that eliminate
    // citation hallucination. Every verified authority gets an immutable [AUTH-xx] token anchor, its
    // verbatim citation text, a deterministically-derived Binding/Persuasive tier, its jurisdiction, the
    // verbatim quote pool (the retrieved snippet - never let the model generate quotes from memory), and a
    // proposition limit (the narrow purpose the authority may be used for). The CONTROL RULES enforce the
    // closed universe, the token-anchor mapping discipline, and the Stop-and-Flag [MISSING_AUTHORITY]
    // fail-safe. targetSovereign is the matter's governing US state (null for the matter-less Deep Citations
    // path), used only to characterize tier; it never relaxes any verification gate.
    private static string BuildVerifiedAuthorityTable(IReadOnlyList<WideExternalKnowledgeSnippet> verifiedAuthorities,string? targetSovereign)
    {
        if(verifiedAuthorities.Count==0)
        {
            return "VERIFIED AUTHORITY TABLE: (none independently verified — return an empty keyAuthorities array and do NOT cite any authority as verified; you MAY still explain the POLOXI interpretation, clearly stating the supporting authority has not yet been independently verified. If a legal transition in your prose genuinely requires an authority that is not in this table, insert the placeholder token [MISSING_AUTHORITY: <describe the required legal rule>] rather than inventing a citation.)\n";
        }
        var builder=new StringBuilder();
        builder.Append("VERIFIED AUTHORITY TABLE (CLOSED UNIVERSE — these are the ONLY authorities you may cite; each row is immutable):\n");
        var index=0;
        foreach(var authority in verifiedAuthorities.Take(8))
        {
            index++;
            var tier=DeriveAuthorityTier(authority,targetSovereign);
            builder.Append("  [AUTH-").Append(index.ToString("D2")).Append("]\n");
            builder.Append("    CITATION (copy verbatim, do not reformat): ").Append(Truncate(authority.Title,240)).Append('\n');
            if(!string.IsNullOrWhiteSpace(authority.AuthorityKind))
                builder.Append("    TYPE: ").Append(authority.AuthorityKind).Append('\n');
            builder.Append("    WEIGHT OF AUTHORITY: ").Append(tier).Append('\n');
            if(!string.IsNullOrWhiteSpace(authority.Jurisdiction))
                builder.Append("    JURISDICTION: ").Append(Truncate(authority.Jurisdiction,120)).Append('\n');
            if(!string.IsNullOrWhiteSpace(authority.Url))
                builder.Append("    SOURCE URL (echo as reference, never a different link): ").Append(authority.Url).Append('\n');
            // Verbatim quote pool: the retrieved snippet text. Quotes in the answer MUST come from this pool.
            if(!string.IsNullOrWhiteSpace(authority.Snippet))
                builder.Append("    VERBATIM QUOTE POOL (quote ONLY from this text; never paraphrase into quotation marks): \"").Append(Truncate(authority.Snippet,600)).Append("\"\n");
            // Proposition limit: how strongly the retrieved source actually supports the proposition.
            var supportStatus=authority.PropositionSupportStatus switch
            {
                "VERIFIED_SUPPORT"=>"The retrieved source supports the proposition it was retrieved for; use it ONLY for that narrow proposition.",
                "AUTHORITY_FOUND_BUT_SUPPORT_UNCLEAR"=>"The authority exists but the retrieved text does not clearly support the proposition; cite it cautiously and do NOT overstate its holding.",
                _=>"Use strictly for the narrow proposition the retrieved text establishes; do NOT over-generalize the holding."
            };
            builder.Append("    PROPOSITION LIMIT: ").Append(supportStatus).Append('\n');
        }
        return builder.ToString();
    }

    // Emits the explicit prompt guardrails that reduce citation hallucination to zero: the closed-universe
    // mandate, the token-anchor mapping discipline, and the Stop-and-Flag fail-safe for missing law.
    private static string BuildCitationControlRules()
        =>"\nCONTROL RULES (MANDATORY — these govern how you may use the AUTHORITY TABLE above):\n"
         +"  1. CLOSED-UNIVERSE MANDATE: You operate strictly in a closed universe. You are FORBIDDEN from using outside legal knowledge, memory, or external research tools to introduce, name, quote, or characterize any authority that is not an [AUTH-xx] row in the table above.\n"
         +"  2. TOKEN-ANCHOR MAPPING: Before writing any citation, map your reasoning to the specific [AUTH-xx] token for that authority, then copy its CITATION text verbatim. keyAuthorities entries MUST copy the CITATION text exactly and echo the SOURCE URL (or null). Never cite an authority that lacks an [AUTH-xx] token.\n"
         +"  3. VERBATIM QUOTES ONLY: Any quoted language must be copied verbatim from that authority's VERBATIM QUOTE POOL. Never generate, reconstruct, or paraphrase a quotation from memory.\n"
         +"  4. STOP-AND-FLAG FAIL-SAFE: If an argument or narrative transition requires a legal citation that is NOT present as an [AUTH-xx] row above, do NOT invent one. Instead insert the placeholder token [MISSING_AUTHORITY: <describe the required legal rule>] in your prose and continue.\n";

    // Deterministically characterizes a verified authority as Binding or Persuasive for THIS matter. No LLM:
    // when the authority's jurisdiction matches the matter's governing sovereign (or the authority is that
    // state's statutory/regulatory code), it is binding in that forum; a differing identifiable jurisdiction
    // is persuasive. Federal statutes/regulations are binding within their domain. Unknown jurisdiction →
    // "Tier unknown" so the composer never overstates weight. This only labels the table; it never changes
    // which authorities were verified or admitted.
    private static string DeriveAuthorityTier(WideExternalKnowledgeSnippet authority,string? targetSovereign)
    {
        var authSovereign=Legal.Application.Features.Intelligence.Decision.LegalJurisdictionScope.ExtractSovereign(authority.Jurisdiction);
        var isStatuteOrReg=string.Equals(authority.AuthorityKind,"Statute",StringComparison.OrdinalIgnoreCase)
            ||string.Equals(authority.AuthorityKind,"Regulation",StringComparison.OrdinalIgnoreCase);
        if(!string.IsNullOrWhiteSpace(targetSovereign)&&!string.IsNullOrWhiteSpace(authSovereign))
        {
            if(string.Equals(authSovereign,targetSovereign,StringComparison.OrdinalIgnoreCase))
                return isStatuteOrReg?"Binding (governing-jurisdiction primary law)":"Binding (governing-jurisdiction authority)";
            return "Persuasive (out-of-jurisdiction authority)";
        }
        // Federal primary law is binding within its own domain regardless of the matter's state sovereign.
        var jurisdiction=authority.Jurisdiction;
        if(isStatuteOrReg&&!string.IsNullOrWhiteSpace(jurisdiction)
            &&(jurisdiction.Contains("federal",StringComparison.OrdinalIgnoreCase)||jurisdiction.Contains("United States",StringComparison.OrdinalIgnoreCase)||jurisdiction.Contains("U.S.",StringComparison.OrdinalIgnoreCase)))
            return "Binding (federal primary law)";
        return "Tier unknown (verify weight before relying)";
    }

    // Builds the deterministic user prompt for the Legal Answer Composer from state POLOXI already
    // computed. It carries the POLOXI conclusion (the answer text/deliverable), the winning
    // interpretation, the residual uncertainty, the VERIFIED authorities, and the already-produced
    // POLOXI INTERPRETATION RESULTS as substantive (but explicitly unverified) input. Zero new
    // reasoning happens here: lack of verified evidence changes the EVIDENCE STATUS, not whether an
    // already-resolved interpretation may be presented.
    private string BuildLegalComposerContext(WideSearchRequest request,string poloxiConclusion,string? winnerDisplayName,WideResolutionDeliverableDto? resolutionDeliverable,IReadOnlyList<WideExternalKnowledgeSnippet> verifiedAuthorities,IReadOnlyCollection<WideInterpretiveResultDto> interpretiveResults,string interpretationStatus,string evidenceStatus,decimal? decisionConfidence,decimal decisionEvidenceCoverage,decimal evidenceCoverage,WideEntropyResult finalEntropy,IReadOnlyCollection<WideCandidateDto> candidates,IReadOnlyCollection<PoloxiEvidenceDto> relevantEvidence)
    {
        var builder=new StringBuilder();
        builder.Append("QUESTION: ").Append(Truncate(request.Query,3000)).Append('\n');
        // Selected matter context is a first-class composer input so the attorney answer grounds in the
        // saved incident, jurisdiction, injuries, claims, and demand status instead of reporting them as
        // "not supplied". Bounded, distinct legal fields, allegations tagged unverified.
        var matterSection=BuildMatterContextSection();
        if(!string.IsNullOrEmpty(matterSection))
            builder.Append(BoundContractContext(matterSection,ContractContextPrefixBudgetChars,0)).Append('\n');
        if(!string.IsNullOrWhiteSpace(winnerDisplayName))
            builder.Append("POLOXI RESOLVED INTERPRETATION: ").Append(Truncate(winnerDisplayName,400)).Append('\n');
        builder.Append("INTERPRETATION STATUS: ").Append(interpretationStatus).Append('\n');
        if(decisionConfidence is not null)
            builder.Append("INTERPRETATION CONFIDENCE: ").Append(decisionConfidence.Value.ToString("P0")).Append('\n');
        builder.Append("EVIDENCE STATUS: ").Append(evidenceStatus).Append('\n');
        builder.Append("EVIDENCE COVERAGE: ").Append(evidenceCoverage.ToString("P0")).Append(" | DECISION EVIDENCE COVERAGE: ").Append(decisionEvidenceCoverage.ToString("P0")).Append('\n');
        if(resolutionDeliverable is not null)
        {
            builder.Append("POLOXI DETERMINACY: ").Append(resolutionDeliverable.DeterminacyCode).Append('\n');
            if(!string.IsNullOrWhiteSpace(resolutionDeliverable.Outcome))
                builder.Append("POLOXI OUTCOME: ").Append(Truncate(resolutionDeliverable.Outcome,1500)).Append('\n');
        }
        builder.Append("POLOXI CONCLUSION (do NOT change the substance):\n").Append(Truncate(poloxiConclusion,4000)).Append('\n');
        builder.Append("RESIDUAL UNCERTAINTY: ").Append(finalEntropy.NormalizedEntropy.ToString("P0")).Append('\n');
        // Substantive POLOXI interpretation results: these are the already-resolved meanings POLOXI
        // produced. They are model-derived (not independently verified) unless flagged externally grounded.
        if(interpretiveResults.Count>0)
        {
            builder.Append("POLOXI INTERPRETATION RESULTS (substantive input — present these, but label model-derived ones as not yet independently verified):\n");
            foreach(var result in interpretiveResults.Take(8))
            {
                builder.Append("- [").Append(result.IsExternallyGrounded?"VERIFIED":"MODEL-DERIVED").Append("] ")
                    .Append(Truncate(result.BranchDisplayName,200)).Append(": ").Append(Truncate(result.Interpretation,600)).Append('\n');
                foreach(var item in result.Items.Take(4))
                    builder.Append("    • ").Append(Truncate(item.Name,160)).Append(" — ").Append(Truncate(item.Detail,400)).Append('\n');
            }
        }
        if(verifiedAuthorities.Count==0)
        {
            builder.Append(BuildVerifiedAuthorityTable(verifiedAuthorities,ResolveMatterTargetSovereign(request.Query)));
        }
        else
        {
            builder.Append(BuildVerifiedAuthorityTable(verifiedAuthorities,ResolveMatterTargetSovereign(request.Query)));
            builder.Append(BuildCitationControlRules());
        }
        // WINNING DECISION OUTCOME + ITS FACTORS. The Decision Brief MUST be built from the SAME analysis and
        // factors that made the winning candidate prevail - not a generic summary. Supply the top candidate's
        // own composite/quality/support metadata and its highest-scoring per-branch (Cs) factor dimensions so
        // the brief's analysis walks the actual drivers of the decision.
        var winner=candidates.OrderBy(c=>c.RankNumber).FirstOrDefault();
        if(winner is not null)
        {
            builder.Append("\nWINNING DECISION OUTCOME (the factors below ARE the decision's drivers - build the brief's analysis from these):\n");
            builder.Append("- ").Append(Truncate(winner.DisplayName,200))
                .Append(" | composite=").Append(winner.CompositeScore.ToString("0.000"))
                .Append(" | quality=").Append(winner.QualityScore.ToString("0.000"))
                .Append(" | evidenceConfidence=").Append(winner.EvidenceConfidence.ToString("0.000"))
                .Append(" | evidenceCoverage=").Append(winner.EvidenceCoverage.ToString("P0"))
                .Append(" | supportTier=").Append(winner.SupportTierCode).Append('\n');
            if(!string.IsNullOrWhiteSpace(winner.Detail))builder.Append("  detail=").Append(Truncate(winner.Detail,500)).Append('\n');
            builder.Append("  DECISIVE FACTORS (highest-scoring branch dimensions for this outcome):\n");
            foreach(var branch in winner.BranchScores.OrderByDescending(b=>b.EvidenceScore).Take(8))
                builder.Append("    \u2022 ").Append(Truncate(branch.BranchDisplayName,160)).Append(" = ").Append(branch.EvidenceScore.ToString("0.000")).Append('\n');
            var runnerUp=candidates.OrderBy(c=>c.RankNumber).Skip(1).FirstOrDefault();
            if(runnerUp is not null)
                builder.Append("  STRONGEST ALTERNATIVE (the brief's counterargument must address this): ")
                    .Append(Truncate(runnerUp.DisplayName,200)).Append(" | composite=").Append(runnerUp.CompositeScore.ToString("0.000")).Append('\n');
        }
        if(relevantEvidence.Count>0)
        {
            builder.Append("\nADMITTED EVIDENCE (Evidence tab - actual matter documents/records; ground the brief's analysis and application in these, cite by Title/module, preserve verification state):\n");
            foreach(var ev in relevantEvidence.OrderByDescending(e=>e.RelevanceScore).Take(16))
            {
                builder.Append("- ").Append(Truncate(ev.Title,200))
                    .Append(" | module=").Append(ev.ModuleCode)
                    .Append(" | relevance=").Append(ev.RelevanceScore.ToString("0.000"));
                if(!string.IsNullOrWhiteSpace(ev.Excerpt))builder.Append(" | excerpt=").Append(Truncate(ev.Excerpt,300));
                builder.Append('\n');
            }
        }
        // DETERMINISTIC PROPOSITION ↔ DOCUMENT-EVIDENCE LINKAGE. Projected verbatim from the SAME evidence
        // graph the Evidence tab renders (loaded once per run). Each atomic proposition carries its exact
        // document file + version, page, section path, dimension, verification state, confidence, verbatim
        // quote, and the SUPPORTS/CONTRADICTS/CONTEXT relationship + rationale for every linked source anchor.
        // This is not new reasoning: it hands the composer the precise source citations to ground the brief.
        builder.Append(BuildPropositionEvidenceLinkageSection());
        builder.Append("\nDECISION BRIEF OBJECTIVE: produce the BEST attorney-grade Decision Brief for THIS matter by INTEGRATING the matter + client profile, the admitted evidence, the verified authorities, the POLOXI interpretation results, and the WINNING DECISION OUTCOME's own decisive factors above. The brief must use the SAME analysis and factors that made the winning outcome prevail: the conclusion restates the POLOXI outcome verbatim in substance; the analysis walks the decisive factor dimensions in descending order and ties each to the admitted evidence and matter facts; the application maps the law to THIS matter's facts; the counterargument addresses the strongest alternative named above; and remainingUncertainty/decisiveMissingFact reflect the residual uncertainty. Do not recite coverage percentages as analysis, do not introduce new facts/authorities/scores/rankings beyond those supplied, label unverified material as such, and preserve genuine contradictions.");
        // PASSAGE LINKING: for every authority placed in keyAuthorities, populate its "linkedMatterPassage"
        // with the exact matter passage it grounds (a decisive factor, admitted-evidence excerpt, matter
        // fact, or proposition), quoted VERBATIM from the matter context / admitted evidence above, so the
        // UI renders the authority and the matched matter passage SIDE BY SIDE. If no matching matter
        // material exists in context, set linkedMatterPassage to null — never fabricate a passage.
        builder.Append("\nPASSAGE LINKING: for every authority you place in keyAuthorities, also populate its \"linkedMatterPassage\" with the exact matter passage it grounds (a decisive factor, admitted-evidence excerpt, matter fact, personal-injury profile detail, or proposition), quoted VERBATIM from the matter context / admitted evidence above. If no matching matter material exists in context, set linkedMatterPassage to null \u2014 never fabricate a passage.");
        return builder.ToString();
    }

    // Legal Answer Composer (PRESENTATION ONLY, fail-soft — mirrors the ABV stage). One fast LLM call
    // rewrites the decision POLOXI already made into senior-attorney prose. It never re-runs reasoning,
    // never changes the conclusion, and its result is discarded entirely if the deterministic output
    // guard finds an invented authority or a contradicted conclusion. Any failure returns null and the
    // standard POLOXI answer stands. Never touches ranking, confidence, answer status, or persistence.
    private async Task<WideLegalAnswerDto?> ComposeLegalAnswerAsync(WideSearchRequest request,WideConfiguration configuration,string poloxiConclusion,string? winnerDisplayName,WideResolutionDeliverableDto? resolutionDeliverable,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,IReadOnlyCollection<WideInterpretiveResultDto> interpretiveResults,decimal? decisionConfidence,decimal decisionEvidenceCoverage,decimal evidenceCoverage,WideEntropyResult finalEntropy,IReadOnlyCollection<WideCandidateDto> candidates,IReadOnlyCollection<PoloxiEvidenceDto> relevantEvidence,CancellationToken cancellationToken)
    {
        try
        {
            var verifiedAuthorities=externalKnowledge
                .Where(snippet=>snippet.AuthorityIdentityVerified&&!string.IsNullOrWhiteSpace(snippet.Title))
                .OrderByDescending(snippet=>snippet.PropositionSupportScore)
                .ThenByDescending(snippet=>snippet.Score)
                .ToArray();
            // Interpretation status is independent from evidence status. POLOXI can RESOLVE a legal
            // interpretation from model knowledge even when zero authorities were independently verified;
            // the attorney answer must present that interpretation (labeled unverified), not refuse it.
            var determinacy=resolutionDeliverable?.DeterminacyCode;
            var interpretationStatus=string.Equals(determinacy,"BLOCKED",StringComparison.OrdinalIgnoreCase)?"UNRESOLVED"
                :interpretiveResults.Count==0?"UNRESOLVED"
                :string.Equals(determinacy,"PARTIAL",StringComparison.OrdinalIgnoreCase)?"PARTIALLY_RESOLVED"
                :"RESOLVED";
            var evidenceStatus=verifiedAuthorities.Length==0?"UNVERIFIED"
                :decisionEvidenceCoverage>=0.75m?"VERIFIED"
                :"PARTIALLY_VERIFIED";
            var userPrompt=BuildLegalComposerContext(request,poloxiConclusion,winnerDisplayName,resolutionDeliverable,verifiedAuthorities,interpretiveResults,interpretationStatus,evidenceStatus,decisionConfidence,decisionEvidenceCoverage,evidenceCoverage,finalEntropy,candidates,relevantEvidence);
            VerifyMatterPrompt(userPrompt,"WIDE_LEGAL_ANSWER");
            var result=await aiProviderRouter.GenerateAsync(request.TenantId,AnswerFeatureCode(request),
                await GetWideSystemPromptAsync(request,IntelligencePromptCodes.WideLegalAnswer,cancellationToken),
                userPrompt,
                LegalAnswerSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"WIDE_LEGAL_ANSWER",null,request.CorrelationId,"Intelligent Search Wide"),DeepCitationModel(configuration,request),cancellationToken);
            var proposal=JsonSerializer.Deserialize<LegalAnswerProposal>(result.Content,JsonOptions);
            return ValidateLegalAnswer(proposal,verifiedAuthorities,winnerDisplayName,resolutionDeliverable,interpretationStatus);
        }
        catch(Exception)when(!cancellationToken.IsCancellationRequested)
        {
            // Presentation only: never surface composer failures to the user-facing answer.
            return null;
        }
    }

    // Candidate Landscape Narrative Composer output schema (PRESENTATION ONLY). Mirrors
    // WideCandidateLandscapeDto / WideCandidateNarrativeDto. Every field is prose or a label the UI
    // renders directly; nothing here is a score or a ranking. POLOXI already decided.
    private const string CandidateLandscapeSchema="""
{
  "type": "object",
  "properties": {
    "analysisRunId": { "type": ["string", "null"] },
    "landscape": {
      "type": "object",
      "properties": {
        "presentationState": { "type": "string" },
        "executiveSynthesis": { "type": ["string", "null"] },
        "principalDiscriminators": { "type": "array", "maxItems": 8, "items": { "type": "string" } },
        "materialUnknowns": { "type": "array", "maxItems": 8, "items": { "type": "string" } }
      },
      "required": ["presentationState", "executiveSynthesis", "principalDiscriminators", "materialUnknowns"],
      "additionalProperties": false
    },
    "candidates": {
      "type": "array",
      "maxItems": 24,
      "items": {
        "type": "object",
        "properties": {
          "candidateId": { "type": ["string", "null"] },
          "candidateName": { "type": "string" },
          "presentationRole": { "type": "string" },
          "overviewHeadline": { "type": ["string", "null"] },
          "overviewNarrative": { "type": "string" },
          "keyDrivers": {
            "type": "array",
            "maxItems": 6,
            "items": {
              "type": "object",
              "properties": {
                "label": { "type": "string" },
                "reason": { "type": ["string", "null"] }
              },
              "required": ["label", "reason"],
              "additionalProperties": false
            }
          },
          "primaryRiskLabel": { "type": ["string", "null"] },
          "primaryRiskReason": { "type": ["string", "null"] },
          "strongestAlternativeName": { "type": ["string", "null"] },
          "strongestAlternativeDiscriminator": { "type": ["string", "null"] },
          "mappedOutcomeCodes": { "type": "array", "maxItems": 9, "items": { "type": "string" } },
          "fullAnalysis": {
            "type": ["object", "null"],
            "properties": {
              "executiveAssessment": { "type": ["string", "null"] },
              "whyCurrentPosition": { "type": ["string", "null"] },
              "evidenceAndAuthorityPosition": { "type": ["string", "null"] },
              "comparisonWithStrongestAlternative": { "type": ["string", "null"] },
              "strongestCaseAgainst": { "type": ["string", "null"] },
              "materialUncertainty": { "type": ["string", "null"] },
              "whatStrengthensCandidate": { "type": ["string", "null"] },
              "whatWeakensCandidate": { "type": ["string", "null"] },
              "whatCouldChangePosition": { "type": ["string", "null"] },
              "nextBestInformation": { "type": ["string", "null"] },
              "currentDecisionPosition": { "type": ["string", "null"] }
            },
            "required": ["executiveAssessment", "whyCurrentPosition", "evidenceAndAuthorityPosition", "comparisonWithStrongestAlternative", "strongestCaseAgainst", "materialUncertainty", "whatStrengthensCandidate", "whatWeakensCandidate", "whatCouldChangePosition", "nextBestInformation", "currentDecisionPosition"],
            "additionalProperties": false
          }
        },
        "required": ["candidateId", "candidateName", "presentationRole", "overviewHeadline", "overviewNarrative", "keyDrivers", "primaryRiskLabel", "primaryRiskReason", "strongestAlternativeName", "strongestAlternativeDiscriminator", "mappedOutcomeCodes", "fullAnalysis"],
        "additionalProperties": false
      }
    }
  },
  "required": ["analysisRunId", "landscape", "candidates"],
  "additionalProperties": false
}
""";

    // LLM proposal shapes for the Candidate Landscape composer (deserialized from CandidateLandscapeSchema).
    private sealed record CandidateDriverProposal(string? Label,string? Reason);
    private sealed record CandidateFullAnalysisProposal(string? ExecutiveAssessment,string? WhyCurrentPosition,string? EvidenceAndAuthorityPosition,string? ComparisonWithStrongestAlternative,string? StrongestCaseAgainst,string? MaterialUncertainty,string? WhatStrengthensCandidate,string? WhatWeakensCandidate,string? WhatCouldChangePosition,string? NextBestInformation,string? CurrentDecisionPosition);
    private sealed record CandidateNarrativeProposal(string? CandidateId,string? CandidateName,string? PresentationRole,string? OverviewHeadline,string? OverviewNarrative,IReadOnlyList<CandidateDriverProposal>? KeyDrivers,string? PrimaryRiskLabel,string? PrimaryRiskReason,string? StrongestAlternativeName,string? StrongestAlternativeDiscriminator,IReadOnlyList<string>? MappedOutcomeCodes,CandidateFullAnalysisProposal? FullAnalysis);
    private sealed record CandidateLandscapeOuterProposal(string? PresentationState,string? ExecutiveSynthesis,IReadOnlyList<string>? PrincipalDiscriminators,IReadOnlyList<string>? MaterialUnknowns);
    private sealed record CandidateLandscapeProposal(string? AnalysisRunId,CandidateLandscapeOuterProposal? Landscape,IReadOnlyList<CandidateNarrativeProposal>? Candidates);

    // Builds the deterministic user prompt for the Candidate Landscape composer from state POLOXI already
    // computed: the whole candidate set with ranks, composite/quality/evidence signals, support tiers,
    // constraint status, branch-level scores, the resolved interpretation, and residual uncertainty. Zero
    // new reasoning happens here; the composer only explains the competitive landscape it is handed.
    // Total user-prompt character budget for the Candidate Landscape composer. The governed AI safety guard
    // (Intelligence.Safety.MaximumInputCharacters, migration 0430 = 100000) is enforced over systemPrompt +
    // userPrompt together; truncating individual fields is NOT enough because a rich matter + 20 evidence +
    // 16 sources + 16 interpretive items can still overflow the guard and trip INPUT_LENGTH_EXCEEDED, which
    // silently drops the composer to the degraded deterministic fallback. This leaves generous headroom for
    // the system prompt and the appended canonical-outcome mapping block so the real narrative always runs.
    private const int CandidateLandscapeUserPromptBudget=60000;
    // Hard cap for the uncapped matter + client profile section so a long Description cannot alone exhaust
    // the budget and starve the candidate / evidence / interpretive sections that follow.

    private static string BuildCandidateLandscapeContext(WideSearchRequest request,string executionId,IReadOnlyCollection<WideCandidateDto> candidates,string? winnerDisplayName,string presentationState,decimal? decisionConfidence,WideEntropyResult finalEntropy,IReadOnlyCollection<PoloxiEvidenceDto> relevantEvidence,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,IReadOnlyCollection<WideInterpretiveResultDto> interpretiveResults,string matterContextSection)
    {
        var builder=new StringBuilder();
        builder.Append("QUESTION: ").Append(Truncate(request.Query,3000)).Append('\n');
        builder.Append("ANALYSIS RUN ID: ").Append(executionId).Append('\n');
        builder.Append("PRESENTATION STATE: ").Append(presentationState).Append('\n');
        // MATTER + CLIENT PROFILE CONTEXT (saved Decision Contract values and PI profile). This is the
        // concrete factual spine of the dispute: parties, jurisdiction, incident, injuries, damages,
        // allegations. Every candidate narrative must be grounded in THIS matter, not generic doctrine.
        if(!string.IsNullOrWhiteSpace(matterContextSection))
            builder.Append(BoundContractContext(matterContextSection,ContractContextPrefixBudgetChars,0)).Append('\n');
        if(!string.IsNullOrWhiteSpace(winnerDisplayName))
            builder.Append("CURRENT LEADING INTERPRETATION: ").Append(Truncate(winnerDisplayName,400)).Append('\n');
        if(decisionConfidence is not null)
            builder.Append("DECISION CONFIDENCE: ").Append(decisionConfidence.Value.ToString("P0")).Append('\n');
        builder.Append("RESIDUAL UNCERTAINTY: ").Append(finalEntropy.NormalizedEntropy.ToString("P0")).Append('\n');
        builder.Append("CANDIDATES (authoritative \u2014 explain every one RELATIVE to the others; never add, drop, re-rank, or re-score):\n");
        foreach(var candidate in candidates.OrderBy(c=>c.RankNumber))
        {
            builder.Append("- #").Append(candidate.RankNumber).Append(' ').Append(Truncate(candidate.DisplayName,200))
                .Append(" | composite=").Append(candidate.CompositeScore.ToString("0.000"))
                .Append(" | quality=").Append(candidate.QualityScore.ToString("0.000"))
                .Append(" | evidenceConfidence=").Append(candidate.EvidenceConfidence.ToString("0.000"))
                .Append(" | evidenceCoverage=").Append(candidate.EvidenceCoverage.ToString("P0"))
                .Append(" | supportTier=").Append(candidate.SupportTierCode)
                .Append(" | decisionContract=").Append(candidate.DecisionContractCode??"LEGACY")
                .Append(" | admission=").Append(candidate.AdmissionModeCode)
                .Append(" | interpretiveSupport=").Append(candidate.InterpretiveSupportCount)
                .Append(" | evidenceHosts=").Append(candidate.EvidenceHostSupportCount);
            if(candidate.IsConstraintViolation)builder.Append(" | CONSTRAINT_VIOLATION");
            if(!string.IsNullOrWhiteSpace(candidate.Detail))builder.Append(" | detail=").Append(Truncate(candidate.Detail,400));
            builder.Append('\n');
            foreach(var branch in candidate.BranchScores)
                builder.Append("    \u2022 ").Append(Truncate(branch.BranchDisplayName,160)).Append(" = ").Append(branch.EvidenceScore.ToString("0.000")).Append('\n');
            foreach(var child in candidate.BranchScores.SelectMany(b=>b.ChildScores))
                builder.Append("    Proposition: ").Append(child.BranchDisplayName).Append(" | advisory score=").Append(child.EvidenceScore.ToString("0.000")).Append('\n');
        }
        // ADMITTED EVIDENCE (Evidence tab) + DOCUMENT INTELLIGENCE (retrieved sources) + INTERPRETIVE ANALYSIS.
        // These are authoritative run artifacts already admitted/retrieved upstream. They are supplied so the
        // per-candidate narrative is grounded in the ACTUAL documents, passages, media anchors, and prior
        // branch interpretations rather than scores alone. Never invent sources beyond what is listed here; if
        // a listed item CONTRADICTS a numeric framing, prefer the admitted evidence and reconcile the prose.
        if(relevantEvidence.Count>0&&builder.Length<CandidateLandscapeUserPromptBudget)
        {
            builder.Append("\nADMITTED EVIDENCE (Evidence tab: admission or relevance does not establish authentication, truth, or candidate-specific support; identify the source and preserve any stated limitations):\n");
            foreach(var ev in relevantEvidence.OrderByDescending(e=>e.RelevanceScore).Take(20))
            {
                if(builder.Length>=CandidateLandscapeUserPromptBudget)break;
                builder.Append("- ").Append(Truncate(ev.Title,200))
                    .Append(" | module=").Append(ev.ModuleCode)
                    .Append(" | entityType=").Append(ev.EntityTypeCode)
                    .Append(" | relevance=").Append(ev.RelevanceScore.ToString("0.000"));
                if(ev.MatchedBranches.Count>0)builder.Append(" | branches=").Append(Truncate(string.Join(", ",ev.MatchedBranches),300));
                if(!string.IsNullOrWhiteSpace(ev.LegalDocumentFileName))builder.Append(" | documentFile=").Append(Truncate(ev.LegalDocumentFileName,200));
                if(ev.LegalDocumentVersionId is{} evidenceVersion)builder.Append(" | documentVersionId=").Append(evidenceVersion);
                if(!string.IsNullOrWhiteSpace(ev.Excerpt))builder.Append(" | excerpt=").Append(Truncate(ev.Excerpt,1000));
                builder.Append('\n');
            }
        }
        if(externalKnowledge.Count>0&&builder.Length<CandidateLandscapeUserPromptBudget)
        {
            builder.Append("\nDOCUMENT INTELLIGENCE / RETRIEVED SOURCES (Document Intelligence tab \u2014 label each by its verification state exactly; do NOT upgrade a retrieved/unverified source to verified legal support):\n");
            foreach(var snippet in externalKnowledge
                .OrderByDescending(s=>s.AuthorityIdentityVerified)
                .ThenByDescending(s=>s.PropositionSupportScore)
                .ThenByDescending(s=>s.Score)
                .Take(16))
            {
                if(builder.Length>=CandidateLandscapeUserPromptBudget)break;
                if(string.IsNullOrWhiteSpace(snippet.Title)&&string.IsNullOrWhiteSpace(snippet.Snippet))continue;
                builder.Append("- ").Append(Truncate(string.IsNullOrWhiteSpace(snippet.Title)?snippet.Query:snippet.Title,200))
                    .Append(" | identityVerified=").Append(snippet.AuthorityIdentityVerified?"YES":"NO")
                    .Append(" | supportStatus=").Append(snippet.PropositionSupportStatus??"UNVERIFIED")
                    .Append(" | supportScore=").Append(snippet.PropositionSupportScore.ToString("0.000"));
                if(!string.IsNullOrWhiteSpace(snippet.AuthorityKind))builder.Append(" | kind=").Append(snippet.AuthorityKind);
                if(!string.IsNullOrWhiteSpace(snippet.Jurisdiction))builder.Append(" | jurisdiction=").Append(snippet.Jurisdiction);
                if(!string.IsNullOrWhiteSpace(snippet.SourceProvider))builder.Append(" | provider=").Append(Truncate(snippet.SourceProvider,120));
                if(!string.IsNullOrWhiteSpace(snippet.SourceVersion))builder.Append(" | sourceVersion=").Append(Truncate(snippet.SourceVersion,120));
                if(!string.IsNullOrWhiteSpace(snippet.LegalDocumentFileName))builder.Append(" | documentFile=").Append(Truncate(snippet.LegalDocumentFileName,200));
                if(snippet.LegalDocumentVersionId is{} documentVersion)builder.Append(" | documentVersionId=").Append(documentVersion);
                if(!string.IsNullOrWhiteSpace(snippet.Url))builder.Append(" | sourceReference=").Append(Truncate(snippet.Url,600));
                if(!string.IsNullOrWhiteSpace(snippet.BranchDisplayName))builder.Append(" | branch=").Append(Truncate(snippet.BranchDisplayName,160));
                if(!string.IsNullOrWhiteSpace(snippet.Snippet))builder.Append(" | passage=").Append(Truncate(snippet.Snippet,1000));
                builder.Append('\n');
            }
        }
        if(interpretiveResults.Count>0&&builder.Length<CandidateLandscapeUserPromptBudget)
        {
            builder.Append("\nINTERPRETIVE ANALYSIS (original branch interpretations \u2014 the reasoning behind each dimension; use to explain WHY, preserving any contradictions):\n");
            foreach(var ir in interpretiveResults.OrderByDescending(r=>r.Confidence).Take(16))
            {
                if(builder.Length>=CandidateLandscapeUserPromptBudget)break;
                builder.Append("- ").Append(Truncate(ir.BranchDisplayName,160))
                    .Append(" | confidence=").Append(ir.Confidence.ToString("0.000"))
                    .Append(" | interpretation=").Append(Truncate(ir.Interpretation,500)).Append('\n');
            }
        }
        builder.Append("\nReturn JSON ONLY matching the schema. Write an attorney-grade, case-specific analysis for EVERY candidate using the supplied matter, evidence, retrieved sources, interpretations, and authoritative competition. Explain the candidate's actual procedural or substantive predicate and distinguish it from shared facts that do not establish that predicate. Scores are ranking context, not legal proof or probabilities; state material ties and limitations accurately without repeating telemetry across sections. "
            +"SHORT NARRATIVE (overviewNarrative): 2-4 tight sentences identifying the candidate's decisive case-specific issue, strongest supplied fact or passage, and material limitation. "
            +"LONG NARRATIVE (fullAnalysis fields): organize the analysis around the material legal and factual issues, not a list of highest-scoring branches. For each important issue, identify the specific supplied fact or passage and its source, explain how it bears on the candidate and the closest alternative, address contrary evidence or unresolved predicates, and identify a concrete next step. Use short verbatim excerpts only when supplied; give a page, pinpoint, document version, or citation only when actually provided. "
            +"In evidenceAndAuthorityPosition distinguish a matter assertion, an admitted evidence item, and a retrieved source from an authenticated fact. Identify supplied statutes, regulations, or cases by their exact supplied citation and passage where material; distinguish identity verification from support for the specific proposition, jurisdiction, procedural applicability, and current treatment. An unverified authority is a research lead, not established law; if the applicable rule or supporting passage is missing, identify the precise authority gap instead of inventing a citation, holding, quote, or legal conclusion. Relevance or a shared branch score alone does not establish a candidate-specific evidence link. "
            +"Keep candidate names and identities verbatim, preserve the supplied ranking and verification states, distinguish allegations from established facts, and discuss contradictions without resolving them by assumption. Do not invent facts, quotations, source locations, authorities, scores, or rankings. Make each narrative differential so it cannot be swapped with another candidate without becoming wrong.");
        return builder.ToString();
    }

    // Fallback landscape candidates for a BLOCKED / interpretation-only run that produced no scored
    // candidate. Projects the top-level (L1) competing interpretation branches that survived grounding into
    // provisional WideCandidateDto rows so the Candidate Landscape composer can still produce a per-outcome
    // narrative that the Overview renders. These mirror EXACTLY the branches the Overview L1 fallback cards
    // show (top 3 non-eliminated L1 branches by confidence). Presentation-only: DisplayName, Interpretation,
    // and Confidence are copied verbatim from the persisted branches; no new facts, scores, or rankings.
    // Proposed-outcome landscape source: when no candidate cleared scoring, compose the per-candidate
    // narrative over the SAME proposed outcomes the Overview cards render — the normalized registration-plan
    // candidates (OriginalTitle / MaterialDistinction). This keeps candidate identity verbatim so the UI's
    // per-card narrative match succeeds. Presentation-only; nothing is scored, ranked, or fabricated.
    // Canonical contract landscape (migration 0451). When the Candidate x Branch competition produced no
    // contract-coded candidate rows on a legal EVALUATE run (the hierarchy narrowed entirely into dispositions
    // and no scoring axis survived, so competition bailed), the UI would otherwise show NOTHING for the two
    // independent decision contracts. Project the DB-backed canonical outcomes (P1-P4 PROCEDURAL_DISPOSITION,
    // M1-M6 MATTER_RESOLUTION) directly into provisional rows so BOTH landscapes render, grouped by their
    // DecisionContractCode. These are HONESTLY unscored (CompositeScore 0, no branch scores): they disclose the
    // candidate set the tribunal is choosing among, not a decided winner. No outcome name is hardcoded; every
    // row (name, contract code, contract kind, order) comes straight from _canonicalOutcomeCandidates.
    private IReadOnlyCollection<WideCandidateDto> BuildCanonicalContractLandscapeCandidates()
    {
        if(!IsLegalDecisionEvaluationRun||_canonicalOutcomeCandidates is not{Count:>0})return [];
        var eligible=_canonicalOutcomeCandidates
            .Where(IsCanonicalOutcomeEligible)
            .Where(o=>!string.IsNullOrWhiteSpace(o.Name))
            .OrderBy(o=>o.SortOrder)
            .ToArray();
        if(eligible.Length==0)return [];
        var rank=0;
        return eligible
            .Select(o=>new WideCandidateDto(
                Guid.NewGuid(),
                ++rank,
                o.Name.Trim(),
                string.IsNullOrWhiteSpace(o.Description)?null:o.Description!.Trim(),
                0m,
                [])
            {
                DecisionContractCode=string.IsNullOrWhiteSpace(o.DecisionContractCode)
                    ?ResolveContractCodeForCandidate(o.Name.Trim())
                    :o.DecisionContractCode!.Trim()
            })
            .ToArray();
    }

    private IReadOnlyCollection<WideCandidateDto> BuildProposedLandscapeCandidates()
    {
        if(_legalNormalization is null)return [];
        var rank=0;
        return _legalNormalization.Plan.Candidates
            .Where(c=>!string.IsNullOrWhiteSpace(c.DisplayName))
            .Take(10)
            .Select(c=>new WideCandidateDto(
                Guid.NewGuid(),
                ++rank,
                c.DisplayName.Trim(),
                string.IsNullOrWhiteSpace(c.Identity.Signature)?null:c.Identity.Signature.Trim(),
                0m,
                [])
            {
                DecisionContractCode=ResolveContractCodeForCandidate(c.DisplayName.Trim())
            })
            .ToArray();
    }

    private static IReadOnlyCollection<WideCandidateDto> BuildFallbackLandscapeCandidates(IReadOnlyCollection<WideBranchRecord> survivorsFinal)
    {
        var l1=survivorsFinal
            .Where(branch=>branch.LevelNumber==1&&!branch.IsEliminated)
            .OrderByDescending(branch=>branch.Confidence)
            .Take(3)
            .ToArray();
        if(l1.Length==0)return [];
        var rank=0;
        return l1.Select(branch=>new WideCandidateDto(
                Guid.NewGuid(),
                ++rank,
                branch.DisplayName,
                branch.Interpretation,
                branch.Confidence,
                [new WideCandidateBranchScoreDto(branch.DisplayName,branch.Confidence)]))
            .ToArray();
    }

    // Candidate Landscape Narrative Composer (PRESENTATION ONLY, legal context + POLOXI engine, fail-soft).
    // One LLM call turns the whole decided candidate competition into a coherent landscape plus an
    // individualized per-candidate narrative. It never re-runs reasoning, changes ranking/scores, or
    // introduces new facts; any failure returns null and the standard POLOXI candidate cards stand.
    private async Task<WideCandidateLandscapeDto?> ComposeCandidateLandscapeAsync(WideSearchRequest request,string executionId,IReadOnlyCollection<WideCandidateDto> candidates,string? winnerDisplayName,string answerStatus,decimal? decisionConfidence,WideEntropyResult finalEntropy,IReadOnlyCollection<PoloxiEvidenceDto> relevantEvidence,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,IReadOnlyCollection<WideInterpretiveResultDto> interpretiveResults,int landscapeShardSize,int landscapeFullNarrativeTopN,CancellationToken cancellationToken)
    {
        try
        {
            if(candidates.Count==0)return null;
            // INTERPRETIVE until authoritative competition resolves a genuine leader (not a clarification gate).
            var presentationState=string.Equals(answerStatus,"USER_CLARIFICATION_REQUIRED",StringComparison.OrdinalIgnoreCase)?"INTERPRETIVE"
                :string.IsNullOrWhiteSpace(winnerDisplayName)?"INTERPRETIVE"
                :"COMPETED";
            var userPrompt=BuildCandidateLandscapeContext(request,executionId,candidates,winnerDisplayName,presentationState,decisionConfidence,finalEntropy,relevantEvidence,externalKnowledge,interpretiveResults,BuildMatterContextSection());
            var comparisonInspector=BuildDecisionInspector("EVALUATE",interpretiveResults,candidates);
            userPrompt+="\nFACTOR COMPARISON BASIS (saved state; do not infer contradiction from score differences):\n"+JsonSerializer.Serialize(comparisonInspector?.FactorInventory);
            userPrompt+="\nFor each competing outcome, use every supplied factor and child proposition of its SAME-CONTRACT leader as the comparison framework in fullAnalysis.ComparisonWithStrongestAlternative and StrongestCaseAgainst. Explain the actual proposition, attribution, leader-specific and competitor-specific effects, counterevidence, limitations and unresolved prerequisite. Describe a contradiction only when supported by supplied conflicting passages or validated opposing relationships; distinguish a recorded but unverified conflict from established counterevidence. For every unmatched or unsupported factor, identify an explicit verification task in NextBestInformation. Never create a source-backed proposition, relationship or citation from a score difference. Preserve the existing JSON schema.";
            userPrompt+="\nFor each SAME-CONTRACT Current Leader, fullAnalysis.WhyCurrentPosition must give an exhaustive case-specific factor-by-factor explanation, not an ordered score list. Cover all gathered factors and child propositions: exact supplied value or passage, requirement, validated candidate-specific rationale, admission/verification/binding limits, supportive versus adverse versus prerequisite/conditional effects, and unresolved proof. In EvidenceAndAuthorityPosition attribute actual passages and explain applicability only where established. In StrongestCaseAgainst address every saved adverse relation and recorded conflict separately; do not use low scores as counterevidence. In ComparisonWithStrongestAlternative explain the same factors' validated effects on the nearest same-contract alternative, identifying why partial rather than full relief is supported only if the saved propositions establish that distinction. If they do not, explicitly say the legal distinction remains unresolved despite the numeric lead. In NextBestInformation give a concrete task for every unlinked, missing, contradicted or unverified factor. Supplied injury/damages allegations, document counts and topic matches cannot establish wrongful-death prerequisites or legal entitlement. Never invent death, causation, recoverability, fault allocation, payment adjustments, authority applicability or a reason for partial relief.";
            userPrompt=AppendCanonicalOutcomeMappingContext(userPrompt);
            userPrompt+="\nStrongestCaseAgainst must state candidate-specific defeating conditions from validated DEFEATS or required-prerequisite links, their actual propositions, passages and admission limits. Do not substitute the lowest-scoring axes. NextBestInformation must identify the concrete evidence that tests each condition and its separate effect on same-contract alternatives; use saved IV/ADV only when supplied. If no counterfactual sensitivity calculation exists, do not claim an item would most change ranking or supply a numerical flip point. WhatCouldChangePosition must state why unavailable: no evidence-to-score sensitivity model and no recomputed same-contract crossover. Preserve all contrary evidence and unresolved prerequisites.";
            VerifyMatterPrompt(userPrompt,"WIDE_CANDIDATE_LANDSCAPE");
            var systemPrompt=await GetWideSystemPromptAsync(request,IntelligencePromptCodes.WideCandidateLandscape,cancellationToken);
            var featureCode=CandidateLandscapeFeatureCode(request);
            var synthesisModel=SynthesisModel(request);
            // Sharded composition (migration 0462). The single composer call emits one narrative block per
            // candidate (~20K+ output tokens for a full set) and output generation is linear in tokens, so that
            // one call is the SYNTHESIS wall-clock floor. The per-candidate blocks are independent of each other
            // (each reads only the already-scored candidate set), so the set is partitioned (rank order kept)
            // into slices and every slice is composed CONCURRENTLY with the SAME model, system prompt, full-set
            // context and schema; only the narrative OUTPUT is scoped to the slice. Shard results are joined into
            // one proposal (landscape block from the first successful shard, which saw the whole set) and flow
            // through the unchanged identity-guard map + deterministic merge. Content per candidate is identical
            // to the single-call path; a failed shard contributes nothing and the merge fills its candidates.
            // Full-narrative cap (migration 0494): when LandscapeFullNarrativeTopN > 0 and the set is larger,
            // only the top-N ranked candidates are sent to the LLM composer. The FULL candidate set still forms
            // the comparative context (userPrompt above is built from every candidate) and the deterministic
            // merge below still authors every remaining candidate from persisted scores + interpretive results,
            // so ALL candidates stay fully scored, ranked, and narrated - only the LLM output tokens / shard
            // count shrink. 0 = every candidate gets the LLM narrative (unchanged behavior).
            var ordered=candidates.OrderBy(c=>c.RankNumber).ToArray();
            var authored=landscapeFullNarrativeTopN>0&&ordered.Length>landscapeFullNarrativeTopN
                ?ordered.Take(landscapeFullNarrativeTopN).ToArray()
                :ordered;
            if(authored.Length<ordered.Length)
                logger.LogInformation("Candidate landscape full-narrative cap: {Authored} of {Total} candidate(s) authored by the LLM composer (top-N={TopN}); the remaining {Deterministic} candidate(s) use the deterministic narrative. All candidates remain scored and ranked.",authored.Length,ordered.Length,landscapeFullNarrativeTopN,ordered.Length-authored.Length);
            CandidateLandscapeProposal? proposal;
            if(landscapeShardSize>0&&authored.Length>landscapeShardSize)
            {
                var shards=authored.Chunk(landscapeShardSize).ToArray();
                var shardTasks=shards.Select((shard,index)=>ComposeCandidateLandscapeShardAsync(request,executionId,featureCode,systemPrompt,userPrompt,shard,index,synthesisModel,cancellationToken)).ToArray();
                var shardProposals=await Task.WhenAll(shardTasks);
                var successful=shardProposals.Where(p=>p is not null).Select(p=>p!).ToArray();
                logger.LogInformation("Candidate landscape composed in {ShardCount} shard(s) ({Succeeded} succeeded) for execution {ExecutionId}.",shards.Length,successful.Length,executionId);
                proposal=successful.Length==0?null:new CandidateLandscapeProposal(
                    successful[0].AnalysisRunId,
                    successful.Select(p=>p.Landscape).FirstOrDefault(l=>l is not null),
                    successful.SelectMany(p=>p.Candidates??[]).ToArray());
            }
            else
            {
                // Full-narrative cap on the single (non-sharded) composer call: when the top-N cap is active,
                // scope the LLM OUTPUT to the authored candidates ONLY (the same OUTPUT SCOPE contract the
                // shard path uses). Without this the model would narrate EVERY candidate from the full
                // userPrompt, so the cap would save nothing here - the latency win comes from narrating fewer
                // candidates (output generation is linear in tokens). The full candidate set stays the
                // comparative context; the remaining candidates are completed by the deterministic merge below.
                var scopedUserPrompt=userPrompt;
                if(authored.Length<ordered.Length)
                {
                    var scope=new StringBuilder();
                    scope.Append("\nOUTPUT SCOPE (full-narrative cap): the CANDIDATES list above is the complete authoritative set and MUST be used as the comparative context for every judgment. In THIS response, produce the per-candidate narrative entries ONLY for the following candidates (exact names; include each exactly once; do not add any other candidate entries):\n");
                    foreach(var candidate in authored.OrderBy(c=>c.RankNumber))
                        scope.Append("- #").Append(candidate.RankNumber).Append(' ').Append(Truncate(candidate.DisplayName,200)).Append('\n');
                    scope.Append("The top-level landscape block must still describe the WHOLE competition.\n");
                    scopedUserPrompt=userPrompt+scope;
                }
                var result=await aiProviderRouter.GenerateAsync(request.TenantId,featureCode,systemPrompt,scopedUserPrompt,
                    CandidateLandscapeSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"WIDE_CANDIDATE_LANDSCAPE",null,request.CorrelationId,"Intelligent Search Wide"),synthesisModel,cancellationToken);
                proposal=JsonSerializer.Deserialize<CandidateLandscapeProposal>(result.Content,JsonOptions);
            }
            var mapped=MapCandidateLandscape(proposal,executionId,candidates,presentationState,ResolveCanonicalOutcomeMap());
            // Deterministic completeness guarantee: the LLM composer is advisory. Whether it returned null,
            // dropped candidates at the identity guard, or produced no fullAnalysis, EVERY authoritative
            // candidate must still carry a short + long narrative. Build the deterministic landscape from the
            // persisted scores + interpretive results (which always exist for a scored run) and MERGE it so
            // the LLM text wins per-field where present and the deterministic text fills every remaining gap.
            var deterministic=BuildDeterministicLandscape(executionId,candidates,presentationState,interpretiveResults,relevantEvidence,decisionConfidence,finalEntropy);
            return MergeCandidateLandscape(mapped,deterministic,candidates);
        }
        catch(Exception ex)when(!cancellationToken.IsCancellationRequested)
        {
            // Presentation only: never surface composer failures to the user-facing candidate cards,
            // but DO log them. Instead of a silent null (blank Overview narrative), return the deterministic
            // landscape composed from persisted scores + interpretive results so the short and long narrative
            // ALWAYS populate for every candidate, even when the advisory LLM call fails entirely.
            logger.LogWarning(ex,"Candidate landscape composition failed for execution {ExecutionId}; using deterministic narrative fallback. {Message}",executionId,ex.Message);
            try
            {
                var presentationState=string.Equals(answerStatus,"USER_CLARIFICATION_REQUIRED",StringComparison.OrdinalIgnoreCase)||string.IsNullOrWhiteSpace(winnerDisplayName)?"INTERPRETIVE":"COMPETED";
                return BuildDeterministicLandscape(executionId,candidates,presentationState,interpretiveResults,relevantEvidence,decisionConfidence,finalEntropy);
            }
            catch(Exception fallbackEx)
            {
                logger.LogWarning(fallbackEx,"Deterministic landscape fallback also failed for execution {ExecutionId}. {Message}",executionId,fallbackEx.Message);
                return null;
            }
        }
    }

    // One Candidate Landscape shard (migration 0462). Receives the SAME system prompt and full-set user
    // context as the single-call path, plus a scoping block that restricts the narrative OUTPUT to the
    // slice's candidates (named by rank + display name, so the identity guard in MapCandidateLandscape still
    // applies unchanged). Fail-soft per shard: any failure returns null and the caller's merge fills the gap.
    private async Task<CandidateLandscapeProposal?> ComposeCandidateLandscapeShardAsync(WideSearchRequest request,string executionId,string featureCode,string systemPrompt,string fullUserPrompt,IReadOnlyCollection<WideCandidateDto> shard,int shardIndex,string? synthesisModel,CancellationToken cancellationToken)
    {
        try
        {
            // AI.Legal_Execution dedupes on (TenantId, CorrelationId, FeatureCode); give each shard its own
            // correlation suffix so every concurrent composer call is metered/recorded, not just the first.
            var shardCorrelationId=Truncate($"{request.CorrelationId}:ls{shardIndex}",120);
            var scope=new StringBuilder();
            scope.Append("\nOUTPUT SCOPE (sharded composition): the CANDIDATES list above is the complete authoritative set and MUST be used as the comparative context for every judgment. In THIS response, produce the per-candidate narrative entries ONLY for the following candidates (exact names; include each exactly once; do not add any other candidate entries):\n");
            foreach(var candidate in shard.OrderBy(c=>c.RankNumber))
                scope.Append("- #").Append(candidate.RankNumber).Append(' ').Append(Truncate(candidate.DisplayName,200)).Append('\n');
            scope.Append("The top-level landscape block must still describe the WHOLE competition.\n");
            var result=await aiProviderRouter.GenerateAsync(request.TenantId,featureCode,systemPrompt,fullUserPrompt+scope,
                CandidateLandscapeSchema,shardCorrelationId,new("Intelligence",null,null,request.Query,"WIDE_CANDIDATE_LANDSCAPE",null,shardCorrelationId,"Intelligent Search Wide"),synthesisModel,cancellationToken);
            return JsonSerializer.Deserialize<CandidateLandscapeProposal>(result.Content,JsonOptions);
        }
        catch(Exception ex)when(!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex,"Candidate landscape shard ({Count} candidates) failed for execution {ExecutionId}; its candidates fall back to the deterministic narrative. {Message}",shard.Count,executionId,ex.Message);
            return null;
        }
    }

    // Composes a complete WideCandidateLandscapeDto deterministically from values ALREADY computed for the
    // run — every authoritative candidate, its per-branch (Candidate x Branch) scores, and the interpretive
    // results (the same L1..Ln branch reasoning shown in the Interpretation results panel). It fabricates
    // nothing: identities, scores, and interpretation text are copied verbatim. Because it iterates the
    // authoritative candidate set directly, the candidate names ALWAYS match the Overview cards, so the
    // short (OverviewNarrative) and long (FullAnalysis) narrative are guaranteed to populate for every card.
    private WideCandidateLandscapeDto BuildDeterministicLandscape(string executionId,IReadOnlyCollection<WideCandidateDto> candidates,string presentationState,IReadOnlyCollection<WideInterpretiveResultDto> interpretiveResults,IReadOnlyCollection<PoloxiEvidenceDto> admittedEvidence,decimal? decisionConfidence,WideEntropyResult finalEntropy)
    {
        // Per-contract relative-support denominators (migration 0451): each independent decision contract
        // (PROCEDURAL_DISPOSITION vs MATTER_RESOLUTION) competes within its OWN candidate set and its OWN
        // composite-score denominator, so incompatible dispositions never share one relative-support pool.
        // Candidates with no contract fall into a single default group (key ""), preserving legacy behavior.
        static string ContractKeyOf(WideCandidateDto x)=>x.DecisionContractCode?.Trim().ToUpperInvariant()??string.Empty;
        var contractScoreSum=candidates.GroupBy(ContractKeyOf)
            .ToDictionary(g=>g.Key,g=>g.Sum(x=>x.CompositeScore));
        var contractCount=candidates.GroupBy(ContractKeyOf)
            .ToDictionary(g=>g.Key,g=>g.Count());
        // Interpretation text keyed by branch display name so each candidate's branch dimensions can be
        // explained with the actual interpretive reasoning that was retrieved for that branch.
        var interpByBranch=new Dictionary<string,WideInterpretiveResultDto>(StringComparer.OrdinalIgnoreCase);
        foreach(var ir in interpretiveResults)
            if(!string.IsNullOrWhiteSpace(ir.BranchDisplayName)&&!interpByBranch.ContainsKey(ir.BranchDisplayName))
                interpByBranch[ir.BranchDisplayName]=ir;

        // Matter anchor: the saved decision/legal-scope fields that frame WHAT this matter is (parties,
        // jurisdiction, claim, incident). Computed once; every candidate narrative opens against the same
        // factual frame so the outcome is connected to the real matter instead of being a bare score recap.
        var matterAnchor=BuildMatterAnchorText();
        var materialFacts=_matterContext?.MaterialFacts()??[];
        var evidenceItems=admittedEvidence.ToArray();
        var narratives=new List<WideCandidateNarrativeDto>();
        var ordered=candidates.OrderBy(c=>c.IsConstraintViolation).ThenBy(c=>c.RankNumber).ThenByDescending(c=>c.CompositeScore).ToList();
        for(var i=0;i<ordered.Count;i++)
        {
            var c=ordered[i];
            var contractKey=ContractKeyOf(c);
            var contractDenominator=contractScoreSum.GetValueOrDefault(contractKey,0m);
            var contractCompetitors=contractCount.GetValueOrDefault(contractKey,ordered.Count);
            var isLeader=i==0&&!c.IsConstraintViolation;
            var runnerUp=ordered.Where(x=>!ReferenceEquals(x,c)&&!x.IsConstraintViolation&&ContractKeyOf(x)==contractKey).OrderByDescending(x=>x.CompositeScore).FirstOrDefault();
            var supportPct=contractDenominator>0?(int)Math.Round((double)(c.CompositeScore/contractDenominator)*100):0;
            var ranked=c.BranchScores.OrderByDescending(b=>b.EvidenceScore).ToList();
            var topBranch=ranked.FirstOrDefault()?.BranchDisplayName;
            var coveragePct=(int)Math.Round((double)c.EvidenceCoverage*100);
            var tierWord=string.IsNullOrWhiteSpace(c.SupportTierCode)?"moderate":c.SupportTierCode.ToLowerInvariant();

            // Grounding tokens from the candidate name + its strongest branch dimensions, used to pull the
            // matter facts and admitted documents that are topically connected to THIS outcome.
            var tokens=GroundingTokens(c.DisplayName,ranked.Take(6).Select(b=>b.BranchDisplayName));
            var linkedFacts=MatchMatterFields(materialFacts,tokens,4);
            var linkedEvidence=MatchAdmittedEvidence(evidenceItems,tokens,ranked.Select(b=>b.BranchDisplayName),4);
            var linkedItems=TopInterpretiveItems(interpretiveResults,ranked.Select(b=>b.BranchDisplayName),4);

            // SHORT narrative: name THIS candidate, its relative support, viability tier, the branch that
            // most strongly carries it (with interpretation), and the matter it is deciding.
            var shortSb=new StringBuilder();
            shortSb.Append(Truncate(c.DisplayName,300)).Append(c.IsConstraintViolation?" is a ruled-out competitor":isLeader?" is the current leading outcome":" is a competing outcome")
                .Append(" with ").Append(supportPct).Append("% relative support (share of the total composite score across all ").Append(contractCompetitors).Append(" competing candidates)");
            if(!string.IsNullOrWhiteSpace(c.SupportTierCode))
                shortSb.Append(" (").Append(c.SupportTierCode.ToLowerInvariant()).Append(" support tier)");
            shortSb.Append('.');
            if(!string.IsNullOrWhiteSpace(matterAnchor))
                shortSb.Append(" The matter context is ").Append(matterAnchor).Append('.');
            if(!string.IsNullOrWhiteSpace(topBranch))
            {
                shortSb.Append(" Its highest-scoring dimension is \u201C").Append(Truncate(topBranch,160)).Append("\u201D");
                if(interpByBranch.TryGetValue(topBranch!,out var topIr)&&!string.IsNullOrWhiteSpace(topIr.Interpretation))
                    shortSb.Append(": ").Append(Truncate(topIr.Interpretation,200));
                shortSb.Append('.');
            }
            if(linkedEvidence.Count>0)
                shortSb.Append(" Potentially relevant admitted sources include ").Append(Truncate(linkedEvidence[0].Title,120)).Append("; topical matching does not establish support for this outcome.");
            if(ranked.Count>0)
                shortSb.Append(" Evidence coverage is ").Append(coveragePct).Append("% across ").Append(ranked.Count).Append(" scored branch(es).");

            // ── LONG narrative sections ──
            // Executive assessment: frame the outcome against the matter, its standing, and its coverage.
            var exec=new StringBuilder();
            exec.Append(Truncate(c.DisplayName,300)).Append(c.IsConstraintViolation?" currently sits outside the viable field (ruled out on a hard constraint)":isLeader?" currently leads the competing field":" currently competes below the leader")
                .Append(" with ").Append(supportPct).Append("% relative support and a ").Append(tierWord).Append(" support tier. ");
            if(!string.IsNullOrWhiteSpace(matterAnchor))
                exec.Append("The matter in question concerns ").Append(matterAnchor).Append(". ");
            exec.Append("Against that backdrop the outcome was scored across ").Append(c.BranchScores.Count).Append(" decision branch(es) with ").Append(coveragePct).Append("% evidence coverage");
            if(runnerUp is not null)
            {
                var runnerPct=contractDenominator>0?(int)Math.Round((double)(runnerUp.CompositeScore/contractDenominator)*100):0;
                exec.Append(", compared with alternative \u201C").Append(Truncate(runnerUp.DisplayName,160)).Append("\u201D at ").Append(runnerPct).Append("% relative support");
            }
            exec.Append('.');

            // Why current position: the dimensions that carry it, with the actual proposition-level findings.
            var why=new StringBuilder();
            if(ranked.Count>0)
            {
                why.Append("Ordered by decision-branch score, the scored dimensions are: ");
                why.Append(string.Join("; ",ranked.Take(8).Select(b=>$"{Truncate(b.BranchDisplayName,160)} ({b.EvidenceScore:P0})")));
                why.Append(". ");
            }
            if(linkedItems.Count>0)
            {
                why.Append("The findings driving it include ");
                why.Append(string.Join("; ",linkedItems.Select(it=>string.IsNullOrWhiteSpace(it.Detail)?Truncate(it.Name,140):$"{Truncate(it.Name,120)} \u2014 {Truncate(it.Detail,200)}")));
                why.Append(". ");
            }
            why.Append("Branch scores are ranking signals, not proof that a dimension supports this particular outcome.");

            // Evidence and authority: tie the position to the admitted documents and interpretive reasoning.
            var evidence=new StringBuilder();
            if(linkedEvidence.Count>0)
            {
                evidence.Append("Potentially relevant admitted sources identified by topic; their relationship to this outcome requires review:\n");
                foreach(var e in linkedEvidence)
                    evidence.Append("\u2022 ").Append(Truncate(e.Title,160)).Append(" [").Append(string.IsNullOrWhiteSpace(e.ModuleCode)?"source":e.ModuleCode).Append(", relevance ").Append(e.RelevanceScore.ToString("P0")).Append(']')
                        .Append(string.IsNullOrWhiteSpace(e.Excerpt)?string.Empty:": "+Truncate(e.Excerpt,240)).Append('\n');
            }
            foreach(var b in ranked.Take(5))
                if(interpByBranch.TryGetValue(b.BranchDisplayName,out var ir)&&!string.IsNullOrWhiteSpace(ir.Interpretation))
                    evidence.Append("\u2022 ").Append(Truncate(b.BranchDisplayName,160)).Append(" (").Append(b.EvidenceScore.ToString("P0")).Append("): ").Append(Truncate(ir.Interpretation,320)).Append('\n');
            if(evidence.Length==0)
                evidence.Append("No topically matched admitted source or branch interpretation is available in this fallback. Review the underlying evidence and applicable authority before relying on this assessment.");

            // Comparison with the strongest alternative.
            string? comparison=null;
            if(runnerUp is not null&&!c.IsConstraintViolation)
            {
                var runnerPct=contractDenominator>0?(int)Math.Round((double)(runnerUp.CompositeScore/contractDenominator)*100):0;
                var margin=supportPct-runnerPct;
                comparison=$"Compared with \u201C{Truncate(runnerUp.DisplayName,160)}\u201D, the displayed relative-support shares are {supportPct}% and {runnerPct}% (a {Math.Abs(margin)}-point difference after rounding). These scores do not by themselves establish which evidence distinguishes the outcomes.";
            }

            // Strongest case against: the weakest branches and any linked contradictions.
            var against=new StringBuilder();
            var weak=ranked.OrderBy(b=>b.EvidenceScore).Take(3).ToList();
            if(weak.Count>0)
            {
                against.Append("The lowest-scoring dimensions are: ");
                against.Append(string.Join("; ",weak.Select(b=>$"{Truncate(b.BranchDisplayName,160)} ({b.EvidenceScore:P0})")));
                against.Append(". Their candidate-specific significance and any contrary evidence require review.");
            }

            // Material uncertainty.
            var residual=new StringBuilder();
            residual.Append("Residual uncertainty across the field is ").Append(finalEntropy.NormalizedEntropy.ToString("P0"));
            if(decisionConfidence is not null)residual.Append("; decision confidence is ").Append(decisionConfidence.Value.ToString("P0"));
            residual.Append('.');
            if(coveragePct<100)residual.Append(" Coverage is below full, so unscored branches remain a source of drift.");

            // What strengthens / weakens.
            var strongest=ranked.Take(3).Select(b=>Truncate(b.BranchDisplayName,160)).ToList();
            var strengthen=new StringBuilder();
            if(strongest.Count>0)
                strengthen.Append("Review the evidence and applicability of the higher-scoring dimensions \u2014 ").Append(string.Join(", ",strongest)).Append(" \u2014 to this outcome. ");
            var unverifiedFact=linkedFacts.FirstOrDefault(f=>f.Provenance==MatterFieldProvenance.Supplied);
            if(unverifiedFact is not null)
                strengthen.Append("Seek corroboration for the supplied matter fact \u201C").Append(Truncate(unverifiedFact.Label,120)).Append("\u201D; admission alone does not establish verification.");
            string? weakens=weak.Count>0?$"Review whether the lower-scoring dimensions ({string.Join(", ",weak.Select(b=>Truncate(b.BranchDisplayName,120)))}) are material to this outcome and whether the record contradicts or supports them.":null;

            // What could change position + next best information.
            string? couldChange="New evidence or authority may affect the comparison, but this fallback does not calculate a flip point or establish how new information would change the ranking.";
            var nextBest=new StringBuilder();
            if(unverifiedFact is not null)
                nextBest.Append("Obtain documentary corroboration for \u201C").Append(Truncate(unverifiedFact.Label,120)).Append("\u201D. ");
            if(weak.Count>0)
                nextBest.Append("Review the lower-scoring dimension \u2014 ").Append(Truncate(weak[0].BranchDisplayName,140)).Append(" \u2014 and obtain candidate-specific evidence if it is material.");
            if(nextBest.Length==0)
                nextBest.Append("Review the candidate-specific evidence and applicable authority before relying on the current reading.");

            string? currentPosition=$"The supplied competition places this outcome {(isLeader?"first":c.IsConstraintViolation?"outside the viable field":"among the alternatives")} at {supportPct}% relative support ({tierWord} tier). The score is not a probability or a verified legal conclusion.";

            var full=new WideCandidateFullAnalysisNarrativeDto(
                exec.ToString(),
                why.Length>0?why.ToString():null,
                evidence.ToString().Trim(),
                comparison,
                against.Length>0?against.ToString():null,
                residual.ToString(),
                strengthen.Length>0?strengthen.ToString().Trim():null,
                weakens,
                couldChange,
                nextBest.ToString().Trim(),
                currentPosition);

            narratives.Add(new WideCandidateNarrativeDto(
                null,
                c.DisplayName,
                c.IsConstraintViolation?"COMPETED_CANDIDATE":isLeader?"AUTHORITATIVE_LEADER":"COMPETED_CANDIDATE",
                null,
                shortSb.ToString(),
                [],
                null,
                null,
                null,
                null,
                full));
        }

        // Candidate-set & denominator disclosure: relative-support percentages shown on every card are each
        // candidate's composite score as a share of the TOTAL composite score across the COMPLETE competing
        // set below. Stating the count + basis prevents the "shares don't sum / hidden candidate" confusion
        // that arises when only the top cards are read in isolation.
        var competingCount=ordered.Count(c=>!c.IsConstraintViolation);
        var ruledOutCount=ordered.Count-competingCount;
        // Distinct decision contracts present (excluding the default/no-contract group) determines whether
        // relative support is scoped to multiple independent landscapes (migration 0451) or a single pool.
        var distinctContracts=candidates.Select(ContractKeyOf).Where(k=>k.Length>0).Distinct().Count();
        var disclosure=new StringBuilder();
        if(distinctContracts>1)
        {
            disclosure.Append("Relative support is each candidate's composite score as a share of the total composite score WITHIN ITS OWN decision contract (")
                .Append(distinctContracts).Append(" independent landscapes). Shares sum to 100% within each contract separately, never across contracts, so incompatible dispositions are never compared on a shared denominator. The set spans ")
                .Append(ordered.Count).Append(" candidate(s) (").Append(competingCount).Append(" competing");
        }
        else
        {
            disclosure.Append("Relative support is each candidate's composite score as a share of the total composite score across the complete set of ")
                .Append(ordered.Count).Append(" candidate(s) (").Append(competingCount).Append(" competing");
        }
        if(ruledOutCount>0)disclosure.Append(" + ").Append(ruledOutCount).Append(" ruled-out");
        disclosure.Append(distinctContracts>1?").":"); the shares are normalized over the full set and therefore sum to 100% only across all listed candidates, not any subset.");

        return new WideCandidateLandscapeDto(
            executionId,
            presentationState,
            disclosure.ToString(),
            [],
            [],
            narratives);
    }

    // ── Deterministic grounding helpers (DB/run data only; no fabrication) ──

    // A short factual frame of the matter built from the saved Decision/Legal-scope fields (e.g. parties,
    // jurisdiction, claim type, incident). Empty when no matter context was loaded.
    private string BuildMatterAnchorText()
    {
        if(_matterContext is null)return string.Empty;
        var parts=_matterContext.Decision.Concat(_matterContext.LegalScope)
            .Where(f=>f.HasValue)
            .Select(f=>$"{f.Label}: {Truncate(f.Value?.Trim(),120)}")
            .Take(4)
            .ToList();
        return string.Join("; ",parts);
    }

    // Normalized token set from a candidate name plus its strongest branch labels, used to associate the
    // outcome with topically-related matter facts and admitted documents.
    private static HashSet<string> GroundingTokens(string candidateName,IEnumerable<string> branchNames)
    {
        var corpus=candidateName+" "+string.Join(" ",branchNames);
        return DomainPackEvidencePresenceMatcher.NormalizeCorpusTokens(corpus).Where(t=>t.Length>3).ToHashSet(StringComparer.Ordinal);
    }

    private static IReadOnlyList<MatterContextField> MatchMatterFields(IReadOnlyList<MatterContextField> fields,HashSet<string> tokens,int max)
    {
        if(fields.Count==0||tokens.Count==0)return [];
        return fields
            .Select(f=>(Field:f,Hits:DomainPackEvidencePresenceMatcher.NormalizeCorpusTokens(f.Label+" "+f.Value).Count(tokens.Contains)))
            .Where(x=>x.Hits>0)
            .OrderByDescending(x=>x.Hits)
            .Take(max)
            .Select(x=>x.Field)
            .ToList();
    }

    private static IReadOnlyList<PoloxiEvidenceDto> MatchAdmittedEvidence(IReadOnlyList<PoloxiEvidenceDto> evidence,HashSet<string> tokens,IEnumerable<string> branchNames,int max)
    {
        if(evidence.Count==0)return [];
        var branchSet=branchNames.Where(b=>!string.IsNullOrWhiteSpace(b)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return evidence
            .Select(e=>(Evidence:e,
                Hits:DomainPackEvidencePresenceMatcher.NormalizeCorpusTokens(e.Title+" "+(e.Excerpt??string.Empty)).Count(tokens.Contains)
                    +(e.MatchedBranches?.Count(branchSet.Contains)??0)))
            .Where(x=>x.Hits>0)
            .OrderByDescending(x=>x.Hits).ThenByDescending(x=>x.Evidence.RelevanceScore)
            .Take(max)
            .Select(x=>x.Evidence)
            .ToList();
    }

    private static IReadOnlyList<WideInterpretiveResultItemDto> TopInterpretiveItems(IReadOnlyCollection<WideInterpretiveResultDto> interpretiveResults,IEnumerable<string> branchNames,int max)
    {
        var branchSet=branchNames.Where(b=>!string.IsNullOrWhiteSpace(b)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return interpretiveResults
            .Where(ir=>branchSet.Count==0||branchSet.Contains(ir.BranchDisplayName))
            .SelectMany(ir=>ir.Items??[])
            .Where(it=>!string.IsNullOrWhiteSpace(it.Name))
            .OrderByDescending(it=>it.Score??0)
            .ThenBy(it=>it.RankNumber)
            .Take(max)
            .ToList();
    }

    // Merges the advisory LLM landscape over the deterministic landscape so no candidate is ever left
    // without a narrative. For each authoritative candidate, the LLM narrative is used when it exists and
    // carries usable text; otherwise the deterministic narrative fills in. Per-field fallback is applied to
    // FullAnalysis so a partial LLM result (short only, or some sections null) is completed deterministically.
    private static WideCandidateLandscapeDto MergeCandidateLandscape(WideCandidateLandscapeDto? llm,WideCandidateLandscapeDto deterministic,IReadOnlyCollection<WideCandidateDto> candidates)
    {
        var llmByName=new Dictionary<string,WideCandidateNarrativeDto>(StringComparer.OrdinalIgnoreCase);
        foreach(var n in llm?.Candidates??[])
            if(!string.IsNullOrWhiteSpace(n.CandidateName)&&!llmByName.ContainsKey(n.CandidateName))
                llmByName[n.CandidateName]=n;
        var detByName=new Dictionary<string,WideCandidateNarrativeDto>(StringComparer.OrdinalIgnoreCase);
        foreach(var n in deterministic.Candidates)
            if(!string.IsNullOrWhiteSpace(n.CandidateName)&&!detByName.ContainsKey(n.CandidateName))
                detByName[n.CandidateName]=n;

        var merged=new List<WideCandidateNarrativeDto>();
        foreach(var det in deterministic.Candidates)
        {
            if(llmByName.TryGetValue(det.CandidateName,out var authored)&&!string.IsNullOrWhiteSpace(authored.OverviewNarrative))
            {
                var fa=MergeFullAnalysis(authored.FullAnalysis,det.FullAnalysis);
                merged.Add(authored with { FullAnalysis = fa });
            }
            else
            {
                merged.Add(det);
            }
        }

        // Preserve the richer landscape-level synthesis/discriminators from the LLM when it ran.
        return new WideCandidateLandscapeDto(
            llm?.AnalysisRunId??deterministic.AnalysisRunId,
            string.IsNullOrWhiteSpace(llm?.PresentationState)?deterministic.PresentationState:llm!.PresentationState,
            llm?.ExecutiveSynthesis,
            llm?.PrincipalDiscriminators??[],
            llm?.MaterialUnknowns??[],
            merged);
    }

    // Per-field completion of a candidate's FullAnalysis: the authored (LLM) section wins when non-blank,
    // otherwise the deterministic section fills the gap, so a partial LLM result never leaves blank sections.
    private static WideCandidateFullAnalysisNarrativeDto? MergeFullAnalysis(WideCandidateFullAnalysisNarrativeDto? authored,WideCandidateFullAnalysisNarrativeDto? deterministic)
    {
        if(authored is null)return deterministic;
        if(deterministic is null)return authored;
        static string? Pick(string? a,string? b)=>string.IsNullOrWhiteSpace(a)?b:a;
        return new WideCandidateFullAnalysisNarrativeDto(
            Pick(authored.ExecutiveAssessment,deterministic.ExecutiveAssessment),
            Pick(authored.WhyCurrentPosition,deterministic.WhyCurrentPosition),
            Pick(authored.EvidenceAndAuthorityPosition,deterministic.EvidenceAndAuthorityPosition),
            Pick(authored.ComparisonWithStrongestAlternative,deterministic.ComparisonWithStrongestAlternative),
            Pick(authored.StrongestCaseAgainst,deterministic.StrongestCaseAgainst),
            Pick(authored.MaterialUncertainty,deterministic.MaterialUncertainty),
            Pick(authored.WhatStrengthensCandidate,deterministic.WhatStrengthensCandidate),
            Pick(authored.WhatWeakensCandidate,deterministic.WhatWeakensCandidate),
            Pick(authored.WhatCouldChangePosition,deterministic.WhatCouldChangePosition),
            Pick(authored.NextBestInformation,deterministic.NextBestInformation),
            Pick(authored.CurrentDecisionPosition,deterministic.CurrentDecisionPosition));
    }

    // Deterministic projection of the composer proposal into the presentation DTO. Preserves candidate
    // identity (only candidate names matching the authoritative set are kept) and drops the whole result
    // when no usable narrative survives, so the standard POLOXI cards are shown instead of a partial hybrid.
    private static WideCandidateLandscapeDto? MapCandidateLandscape(CandidateLandscapeProposal? proposal,string executionId,IReadOnlyCollection<WideCandidateDto> candidates,string presentationState,IReadOnlyDictionary<string,DecisionDomainPackOutcomeCandidateDto> canonicalOutcomeMap)
    {
        if(proposal?.Candidates is null||proposal.Candidates.Count==0)return null;
        var known=candidates.ToDictionary(c=>c.DisplayName.Trim(),StringComparer.OrdinalIgnoreCase);
        var narratives=new List<WideCandidateNarrativeDto>();
        foreach(var candidate in proposal.Candidates)
        {
            if(string.IsNullOrWhiteSpace(candidate.CandidateName)||string.IsNullOrWhiteSpace(candidate.OverviewNarrative))continue;
            var name=candidate.CandidateName.Trim();
            // Identity guard: keep only candidates that match an authoritative candidate name (either direction).
            var matched=known.Keys.FirstOrDefault(key=>key.Equals(name,StringComparison.OrdinalIgnoreCase)||key.Contains(name,StringComparison.OrdinalIgnoreCase)||name.Contains(key,StringComparison.OrdinalIgnoreCase));
            if(matched is null)continue;
            var drivers=(candidate.KeyDrivers??[])
                .Where(driver=>!string.IsNullOrWhiteSpace(driver.Label))
                .Select(driver=>new WideCandidateDriverDto(driver.Label!.Trim(),string.IsNullOrWhiteSpace(driver.Reason)?null:driver.Reason!.Trim()))
                .ToArray();
            WideCandidateFullAnalysisNarrativeDto? full=null;
            if(candidate.FullAnalysis is { } fa)
                full=new(
                    CleanOrNull(fa.ExecutiveAssessment),CleanOrNull(fa.WhyCurrentPosition),CleanOrNull(fa.EvidenceAndAuthorityPosition),
                    CleanOrNull(fa.ComparisonWithStrongestAlternative),CleanOrNull(fa.StrongestCaseAgainst),CleanOrNull(fa.MaterialUncertainty),
                    CleanOrNull(fa.WhatStrengthensCandidate),CleanOrNull(fa.WhatWeakensCandidate),CleanOrNull(fa.WhatCouldChangePosition),
                    CleanOrNull(fa.NextBestInformation),CleanOrNull(fa.CurrentDecisionPosition));
            narratives.Add(new(
                CleanOrNull(candidate.CandidateId),
                known[matched].DisplayName,
                string.IsNullOrWhiteSpace(candidate.PresentationRole)?"OTHER":candidate.PresentationRole!.Trim(),
                CleanOrNull(candidate.OverviewHeadline),
                candidate.OverviewNarrative!.Trim(),
                drivers,
                CleanOrNull(candidate.PrimaryRiskLabel),
                CleanOrNull(candidate.PrimaryRiskReason),
                CleanOrNull(candidate.StrongestAlternativeName),
                CleanOrNull(candidate.StrongestAlternativeDiscriminator),
                full)
                { MappedOutcomes = ResolveMappedOutcomes(candidate.MappedOutcomeCodes,canonicalOutcomeMap,$"{known[matched].DisplayName} {candidate.OverviewHeadline} {candidate.OverviewNarrative}") });
        }
        if(narratives.Count==0)return null;
        var landscape=proposal.Landscape;
        var state=string.IsNullOrWhiteSpace(landscape?.PresentationState)?presentationState:landscape!.PresentationState!.Trim();
        return new(
            CleanOrNull(proposal.AnalysisRunId)??executionId,
            state,
            CleanOrNull(landscape?.ExecutiveSynthesis),
            (landscape?.PrincipalDiscriminators??[]).Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>x.Trim()).ToArray(),
            (landscape?.MaterialUnknowns??[]).Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>x.Trim()).ToArray(),
            narratives);
    }

    private static string? CleanOrNull(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim();

    // Advisory Domain Pack outcome-mapping support (UseDomainPack only). The LLM Decision Outcome keeps
    // its own scored identity as the C card; this layer associates it with zero-or-more canonical Domain
    // Pack OutcomeCandidates by legal MEANING. Presentation/routing ONLY — it never scores, ranks,
    // selects, eliminates, or establishes eligibility, and it never alters POLOXI Core competition,
    // normalization, or the C5/C9 verification gates. Everything is fail-soft: an absent pack, an empty
    // map, or invalid codes simply yield no sub-line, and the outcome card is unchanged.

    // Builds a case-insensitive OutcomeCode -> canonical OutcomeCandidate lookup from the resolved DB-backed
    // pack (carrying Name + RoleCode + RequiresVerification for lifecycle labeling). Only populated in
    // UseDomainPack mode with a resolved pack; empty otherwise so the OFF path and non-pack runs carry no mapping.
    private IReadOnlyDictionary<string,DecisionDomainPackOutcomeCandidateDto> ResolveCanonicalOutcomeMap()
    {
        if(!_useDomainPack||_canonicalOutcomeCandidates is not{Count:>0})
            return new Dictionary<string,DecisionDomainPackOutcomeCandidateDto>(StringComparer.OrdinalIgnoreCase);
        var map=new Dictionary<string,DecisionDomainPackOutcomeCandidateDto>(StringComparer.OrdinalIgnoreCase);
        foreach(var outcome in _canonicalOutcomeCandidates)
        {
            if(string.IsNullOrWhiteSpace(outcome.OutcomeCode)||string.IsNullOrWhiteSpace(outcome.Name))continue;
            map[outcome.OutcomeCode.Trim()]=outcome;
        }
        return map;
    }

    // Appends the canonical OutcomeCandidate list to the composer prompt so the model can emit, per
    // candidate, an advisory mappedOutcomeCodes[] drawn ONLY from these codes (chosen by MEANING, empty
    // when none fit). No-op (prompt unchanged) unless UseDomainPack is on and a pack resolved — so the
    // default path is byte-for-byte unchanged.
    private string AppendCanonicalOutcomeMappingContext(string userPrompt)
    {
        if(!_useDomainPack||_canonicalOutcomeCandidates is not{Count:>0})return userPrompt;
        var builder=new StringBuilder(userPrompt);
        builder.Append("\n\nCANONICAL DOMAIN PACK OUTCOMES (advisory mapping targets — select by MEANING, never by surface keywords; mappedOutcomeCodes[] MUST use ONLY these codes; empty when none fit; never invented):\n");
        foreach(var outcome in _canonicalOutcomeCandidates)
        {
            if(string.IsNullOrWhiteSpace(outcome.OutcomeCode)||string.IsNullOrWhiteSpace(outcome.Name))continue;
            builder.Append("- ").Append(outcome.OutcomeCode.Trim()).Append(" | ").Append(Truncate(outcome.Name.Trim(),160));
            if(!string.IsNullOrWhiteSpace(outcome.RoleCode))builder.Append(" | role=").Append(outcome.RoleCode.Trim());
            // Expose the disposition archetype so the model can see each outcome's prevailing-party polarity
            // (PLAINTIFF_MERITS / DEFENSE_MERITS / SETTLEMENT / NEUTRAL) and never map a plaintiff-favorable
            // candidate to a defense-favorable outcome (or vice versa).
            if(!string.IsNullOrWhiteSpace(outcome.ArchetypeCode))builder.Append(" | archetype=").Append(outcome.ArchetypeCode!.Trim());
            if(!string.IsNullOrWhiteSpace(outcome.Description))builder.Append(" | ").Append(Truncate(outcome.Description!.Trim(),300));
            builder.Append('\n');
        }
        builder.Append("For EVERY candidate above, set mappedOutcomeCodes to the canonical code(s) whose Name/Description/role match its actual legal character (distinguish merits dismissal vs procedural/jurisdictional bar vs voluntary withdrawal). PREVAILING-PARTY CONSISTENCY IS MANDATORY: the mapped outcome's prevailing party MUST match the candidate's. If the candidate resolves in the PLAINTIFF's/claimant's favor (e.g. \"summary judgment granted FOR <plaintiff>\", liability established, plaintiff verdict), you MUST NOT map it to a DEFENSE_MERITS outcome; if it resolves in the DEFENDANT's favor (defense judgment, dismissal, defense verdict), you MUST NOT map it to a PLAINTIFF_MERITS outcome. When polarity is genuinely ambiguous or no archetype matches the candidate's prevailing party, leave mappedOutcomeCodes EMPTY. An empty array is correct and preferred over a polarity-contradicting match. This mapping is advisory/presentation only; it NEVER changes scoring, ranking, selection, or eligibility.");
        return builder.ToString();
    }

    // Deterministically resolves the model's advisory mappedOutcomeCodes[] against the canonical pack
    // lookup: keeps only codes that exist in the pack (dedup, order-preserving), drops anything invented
    // or blank, and projects to (code, name) pairs. Empty when nothing valid maps — the outcome card then
    // shows the muted "No canonical Domain Pack outcome" line.
    private static IReadOnlyCollection<WideCandidateOutcomeMappingDto> ResolveMappedOutcomes(IReadOnlyList<string>? proposedCodes,IReadOnlyDictionary<string,DecisionDomainPackOutcomeCandidateDto> canonicalOutcomeMap,string? candidateText=null)
    {
        if(proposedCodes is null||proposedCodes.Count==0||canonicalOutcomeMap.Count==0)return [];
        // Deterministic prevailing-party polarity of the CANDIDATE itself, derived from its title/narrative
        // (party-role first, outcome keywords as fallback). Used to reject a model-emitted mapping whose
        // canonical archetype contradicts the candidate's own polarity (e.g. "granted FOR <plaintiff>"
        // mapped to a DEFENSE_MERITS outcome). Advisory/presentation guard only — never touches scoring.
        var candidatePolarity=DeriveCandidatePolarity(candidateText);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolved=new List<WideCandidateOutcomeMappingDto>();
        foreach(var raw in proposedCodes)
        {
            if(string.IsNullOrWhiteSpace(raw))continue;
            var code=raw.Trim();
            if(!canonicalOutcomeMap.TryGetValue(code,out var outcome))continue;
            if(!seen.Add(code))continue;
            // Polarity contradiction guard: drop ONLY this mapping (keep the candidate) when the candidate
            // is clearly plaintiff-favorable but the mapped outcome is DEFENSE_MERITS, or vice versa. Never
            // drop on ambiguity (NEUTRAL/SETTLEMENT outcomes or an undetermined candidate polarity).
            var outcomePolarity=ArchetypePolarity(outcome.ArchetypeCode);
            if(candidatePolarity!=0&&outcomePolarity!=0&&candidatePolarity!=outcomePolarity)continue;
            // Carry the authoritative DB-backed lifecycle (RoleCode + RequiresVerification) so the Web card
            // can lead with "Prospective pathway" vs "Historical status \u2014 verification required" without
            // re-deriving the distinction. Advisory/presentation only; never affects scoring or eligibility.
            resolved.Add(new WideCandidateOutcomeMappingDto(code,outcome.Name,string.IsNullOrWhiteSpace(outcome.RoleCode)?null:outcome.RoleCode.Trim(),outcome.RequiresVerification));
        }
        return resolved;
    }

    // Maps a canonical outcome ArchetypeCode to a prevailing-party polarity: +1 plaintiff-favorable,
    // -1 defense-favorable, 0 ambiguous/neutral (SETTLEMENT, NEUTRAL, null/unknown). Data-driven off the
    // DB-backed archetype; no outcome name is hardcoded.
    private static int ArchetypePolarity(string? archetypeCode)=>archetypeCode?.Trim().ToUpperInvariant() switch
    {
        "PLAINTIFF_MERITS"=>1,
        "DEFENSE_MERITS"=>-1,
        _=>0,
    };

    // Derives the candidate's own prevailing-party polarity from its title/narrative. Party-role FIRST
    // ("... for <plaintiff>" / "defense judgment"), outcome keywords as fallback. Returns +1 plaintiff,
    // -1 defense, 0 undetermined. Deliberately conservative: returns 0 unless a clear signal is present,
    // so the mapping guard only fires on an unambiguous contradiction.
    private static int DeriveCandidatePolarity(string? candidateText)
    {
        if(string.IsNullOrWhiteSpace(candidateText))return 0;
        var text=candidateText.ToLowerInvariant();
        var plaintiff=0;
        var defense=0;
        // Party-role signals (strongest).
        if(text.Contains("for the plaintiff")||text.Contains("for plaintiff")||text.Contains("in favor of the plaintiff")||text.Contains("in favor of plaintiff")||text.Contains("plaintiff's favor")||text.Contains("plaintiff verdict")||text.Contains("for the claimant")||text.Contains("for claimant"))plaintiff++;
        if(text.Contains("for the defendant")||text.Contains("for defendant")||text.Contains("in favor of the defendant")||text.Contains("in favor of defendant")||text.Contains("defendant's favor")||text.Contains("defense judgment")||text.Contains("defense verdict")||text.Contains("defendant verdict"))defense++;
        // Disposition keywords (fallback).
        if(text.Contains("liability established")||text.Contains("liability is established")||text.Contains("plaintiff prevails")||text.Contains("judgment for the plaintiff"))plaintiff++;
        if(text.Contains("dismissed")||text.Contains("dismissal")||text.Contains("defendant prevails")||text.Contains("no liability")||text.Contains("summary judgment for the defense"))defense++;
        if(plaintiff>0&&defense==0)return 1;
        if(defense>0&&plaintiff==0)return -1;
        return 0; // mixed or no clear signal → do not fire the guard
    }


    // (no invented authorities); (3) the composed conclusion must not contradict the POLOXI winner or a
    // BLOCKED determinacy. Any violation discards the WHOLE composed answer (returns null) so the
    // standard POLOXI answer is shown instead — never a partially-scrubbed hybrid.
    private static WideLegalAnswerDto? ValidateLegalAnswer(LegalAnswerProposal? proposal,IReadOnlyList<WideExternalKnowledgeSnippet> verifiedAuthorities,string? winnerDisplayName,WideResolutionDeliverableDto? resolutionDeliverable,string interpretationStatus)
    {
        if(proposal is null)return null;
        if(string.IsNullOrWhiteSpace(proposal.Conclusion)||string.IsNullOrWhiteSpace(proposal.Analysis)||string.IsNullOrWhiteSpace(proposal.Application)||string.IsNullOrWhiteSpace(proposal.BottomLine))
            return null;
        // Authority whitelist: a cited authority name must be a substring-match (either direction) of a
        // verified authority title. An unverified/invented citation is DROPPED from the Key Authorities
        // list rather than discarding the entire attorney answer — the conclusion/analysis/application and
        // the ranking still render (they are the POLOXI decision, not the citation). This keeps the answer
        // present when retrieval verified few or zero authorities, while never surfacing an unverified
        // citation as if it were verified.
        var authorities=new List<WideLegalAuthorityDto>();
        foreach(var cited in proposal.KeyAuthorities??[])
        {
            if(string.IsNullOrWhiteSpace(cited.Name)||string.IsNullOrWhiteSpace(cited.Relevance))continue;
            var citedName=cited.Name.Trim();
            var matched=verifiedAuthorities.Any(authority=>
                authority.Title.Contains(citedName,StringComparison.OrdinalIgnoreCase)||
                citedName.Contains(authority.Title,StringComparison.OrdinalIgnoreCase));
            if(!matched)continue; // unverified/invented authority → drop this citation, keep the answer
            authorities.Add(new(citedName,cited.Relevance.Trim(),string.IsNullOrWhiteSpace(cited.Reference)?null:cited.Reference.Trim())
            {
                // Presentation-only: a null/blank linked passage simply renders no matter passage; never a discard.
                LinkedMatterPassage=string.IsNullOrWhiteSpace(cited.LinkedMatterPassage)?null:cited.LinkedMatterPassage.Trim()
            });
        }
        // Conclusion-consistency guard: only when POLOXI genuinely reached NO interpretation (UNRESOLVED)
        // does a definitive conclusion contradict POLOXI. A BLOCKED determinacy driven purely by absent
        // VERIFIED EVIDENCE must NOT suppress a RESOLVED model-derived interpretation — that interpretation
        // is presented with an explicit unverified-evidence disclaimer instead of being refused.
        if(string.Equals(interpretationStatus,"UNRESOLVED",StringComparison.OrdinalIgnoreCase)
            &&resolutionDeliverable is {DeterminacyCode:"BLOCKED"}&&LooksDefinitive(proposal.Conclusion))
            return null;
        // Winner-consistency guard: when POLOXI named a winning interpretation, the composed conclusion
        // must reference it (it may not silently substitute a different answer).
        if(!string.IsNullOrWhiteSpace(winnerDisplayName)
            &&!proposal.Conclusion!.Contains(winnerDisplayName,StringComparison.OrdinalIgnoreCase)
            &&!(proposal.BottomLine!.Contains(winnerDisplayName,StringComparison.OrdinalIgnoreCase))
            &&!(proposal.Application!.Contains(winnerDisplayName,StringComparison.OrdinalIgnoreCase)))
            return null;
        return new(
            proposal.Conclusion!.Trim(),
            StripDanglingAuthorityTokens(proposal.Analysis!.Trim(),verifiedAuthorities.Count),
            authorities,
            StripDanglingAuthorityTokens(proposal.Application!.Trim(),verifiedAuthorities.Count),
            string.IsNullOrWhiteSpace(proposal.Counterargument)?null:StripDanglingAuthorityTokens(proposal.Counterargument.Trim(),verifiedAuthorities.Count),
            string.IsNullOrWhiteSpace(proposal.RemainingUncertainty)?null:StripDanglingAuthorityTokens(proposal.RemainingUncertainty.Trim(),verifiedAuthorities.Count),
            string.IsNullOrWhiteSpace(proposal.DecisiveMissingFact)?null:StripDanglingAuthorityTokens(proposal.DecisiveMissingFact.Trim(),verifiedAuthorities.Count),
            StripDanglingAuthorityTokens(proposal.BottomLine!.Trim(),verifiedAuthorities.Count));
    }

    // Conservative closed-universe cleanup: removes any [AUTH-xx] token anchor whose number does not map to
    // a supplied verified authority (the table emitted exactly 'suppliedCount' anchors, [AUTH-01]..). This
    // prevents a stray anchor from surfacing as a phantom citation while never discarding the answer and
    // never touching [MISSING_AUTHORITY: ...] markers, which are the intended Stop-and-Flag signal. In-range
    // anchors are left intact so the attorney can see the mapping the composer used.
    private static string StripDanglingAuthorityTokens(string text,int suppliedCount)
    {
        if(string.IsNullOrEmpty(text)||!text.Contains("[AUTH-",StringComparison.OrdinalIgnoreCase))return text;
        var cleaned=AuthTokenAnchorRegex.Replace(text,match=>
            int.TryParse(match.Groups[1].Value,out var n)&&n>=1&&n<=suppliedCount?match.Value:string.Empty);
        return System.Text.RegularExpressions.Regex.Replace(cleaned,@"[ \t]{2,}"," ").Trim();
    }

    // Heuristic: does the conclusion assert a definite outcome? Used only by the BLOCKED-determinacy
    // guard to catch a composer overstating a resolution POLOXI did not reach.
    private static bool LooksDefinitive(string? conclusion)
    {
        if(string.IsNullOrWhiteSpace(conclusion))return false;
        var hedges=new[]{"cannot","insufficient","unresolved","unable","more information","not enough","depends on","unclear","indeterminate"};
        return !hedges.Any(hedge=>conclusion.Contains(hedge,StringComparison.OrdinalIgnoreCase));
    }

    // 'POLOXI Engine' filter disabled: complete LLM-based result without POLOXI. One LLM call answers the
    // question directly; the answer is always INTERPRETIVE because nothing is validated against
    // enterprise data. Execution is still audited in POLOXI.WideExecution for governance.
    private async Task<WideSearchResponse> SearchLlmOnlyAsync(WideSearchRequest request,Stopwatch timer,CancellationToken cancellationToken)
    {
        var executionId=await wideRepository.StartWideExecutionAsync(new(request.TenantId,request.UserId,request.Query,request.CorrelationId){MatterId=request.MatterId},cancellationToken);
        try
        {
            var result=await aiProviderRouter.GenerateAsync(request.TenantId,AnswerFeatureCode(request),
                await GetWideSystemPromptAsync(request,IntelligencePromptCodes.WideLlmOnlyAnswer,cancellationToken),
                $"Question: {request.Query}",
                AnswerSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"WIDE_LLM_ONLY",null,request.CorrelationId,"Intelligent Search Wide"),SynthesisModel(request),cancellationToken);
            var answer=JsonSerializer.Deserialize<WideAnswerProposal>(result.Content,JsonOptions)??throw new ValidationException("The Wide LLM-only answer response was empty.");
            var confidence=Math.Clamp(answer.Confidence,0,1);
            timer.Stop();
            await wideRepository.CompleteWideExecutionAsync(request.TenantId,request.UserId,executionId,"COMPLETED","LLM_ONLY",0,1,confidence,"INTERPRETIVE",string.IsNullOrWhiteSpace(answer.Answer)?null:answer.Answer,timer.ElapsedMilliseconds,cancellationToken);
            return new(executionId,request.Query,"COMPLETED","LLM_ONLY",0,1,confidence,"INTERPRETIVE",string.IsNullOrWhiteSpace(answer.Answer)?null:answer.Answer,[],[],answer.SuggestedActions.Select(action=>new WideActionSuggestionDto(action.DisplayName,action.NavigationRoute,action.Rationale)).ToArray(),timer.ElapsedMilliseconds){ExternalReferences=MapExternalReferences(answer),InterpretiveResults=MapInterpretiveResults(answer,[],[]),ProviderCodeUsed=result.ProviderCode,ModelCodeUsed=result.ModelCode,LlmRawItems=(answer.InterpretiveResults??[]).FirstOrDefault(entry=>entry.Items is{Count:>0})?.Items.OrderBy(item=>item.RankNumber).Select((item,index)=>new WideInterpretiveResultItemDto(item.RankNumber>0?item.RankNumber:index+1,item.Name.Trim(),item.Detail.Trim())).ToArray()??[]};
        }
        catch
        {
            timer.Stop();
            await wideRepository.CompleteWideExecutionAsync(request.TenantId,request.UserId,executionId,"FAILED","LLM_ONLY",0,1,0m,"NONE",null,timer.ElapsedMilliseconds,cancellationToken);
            throw;
        }
    }

    // Raw first LLM result for the POLOXI comparison table: one single-shot call carrying ONLY the plain
    // user query — no query contract, no branches, no evidence, no constraints — so the returned ranking
    // is exactly what the model itself would answer in its own chat interface. Fail-soft: any failure
    // returns an empty list and never disturbs the POLOXI pipeline.
    private async Task<IReadOnlyCollection<WideInterpretiveResultItemDto>> GetRawLlmRankingAsync(WideSearchRequest request,CancellationToken cancellationToken)
    {
        try
        {
            var result=await aiProviderRouter.GenerateAsync(request.TenantId,AnswerFeatureCode(request),
                await GetWideSystemPromptAsync(request,IntelligencePromptCodes.WideLlmRawAnswer,cancellationToken),
                $"Question: {request.Query}",
                AnswerSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"WIDE_LLM_RAW",null,request.CorrelationId,"Intelligent Search Wide"),SynthesisModel(request),cancellationToken);
            var answer=JsonSerializer.Deserialize<WideAnswerProposal>(result.Content,JsonOptions);
            var items=(answer?.InterpretiveResults??[]).FirstOrDefault(entry=>entry.Items is{Count:>0})?.Items;
            return items is null?[]:items.OrderBy(item=>item.RankNumber).Select((item,index)=>new WideInterpretiveResultItemDto(item.RankNumber>0?item.RankNumber:index+1,item.Name.Trim(),item.Detail.Trim(),NormalizeScore(item.Score))).ToArray();
        }
        catch
        {
            return [];
        }
    }

    // ── Follow-up intent routing ──────────────────────────────────────────────────────────────────
    // Grounds a single branch against the capability catalog: the branch's interpretation drives a POLOXI
    // search; child evidence is intersected with the parent's evidence (progressive narrowing of the same
    // entity type). Unmapped branches survive as INTERPRETIVE reasoning paths.
    // Pure grounding: reads parent evidence keys but never mutates shared state, so branches within a
    // level can be grounded concurrently. The caller merges results sequentially in branch order.
    private async Task<(string StatusCode,IReadOnlyCollection<PoloxiEvidenceDto> Evidence,HashSet<string> Keys)> GroundBranchAsync(WideBranchRecord branch,PoloxiSearchRequest poloxiRequest,IReadOnlyCollection<PoloxiCapabilityDto> capabilities,int maximumResults,Dictionary<Guid,HashSet<string>> branchEvidenceKeys,CancellationToken cancellationToken)
    {
        var capability=branch.CapabilityCode is null?null:capabilities.FirstOrDefault(item=>item.CapabilityCode.Equals(branch.CapabilityCode,StringComparison.OrdinalIgnoreCase)&&item.ExecutionHandlerCode.Equals("AUTHORIZED_SEARCH_DOCUMENT",StringComparison.OrdinalIgnoreCase));
        if(capability is null)return("INTERPRETIVE",[],new(StringComparer.OrdinalIgnoreCase));
        var searchText=NormalizePoloxiSearchText(branch.SearchText??branch.DisplayName,capability);
        var poloxiBranch=new PoloxiBranchRecord(branch.WideBranchId,branch.ParentWideBranchId,branch.BranchCode,branch.DisplayName,branch.Interpretation,capability.CapabilityCode,"VALID","Wide dynamic grounding.",searchText,capability.SupportsRecency,branch.Confidence,branch.SortOrder);
        var branchEvidence=await repository.ExecutePoloxiBranchAsync(poloxiRequest,poloxiBranch,capability,maximumResults,cancellationToken);
        if(branch.ParentWideBranchId is{}parentId&&branchEvidenceKeys.TryGetValue(parentId,out var parentKeys)&&parentKeys.Any(key=>key.StartsWith($"{capability.EntityTypeCode}:",StringComparison.OrdinalIgnoreCase)))
            branchEvidence=branchEvidence.Where(item=>parentKeys.Contains($"{item.EntityTypeCode}:{item.EntityId:D}")).ToArray();
        var keys=branchEvidence.Select(item=>$"{item.EntityTypeCode}:{item.EntityId:D}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        return("GROUNDED",branchEvidence,keys);
    }

    private async Task<WideIntentProposal> ProposeIntentAsync(WideSearchRequest request,IReadOnlyCollection<PoloxiCapabilityDto> capabilities,WideConfiguration configuration,WideQueryContract? queryContract,CancellationToken cancellationToken)
    {
        var catalog=BuildCatalog(capabilities);
        // V2.1: when a query contract exists, the LLM branches ONLY the ambiguous concepts; hard
        // constraints and output requirements are fixed by the user and must never be reinterpreted.
        var contractContext=(queryContract is null?string.Empty:$"\n{BuildQueryContractContext(queryContract)}")+BuildMatterContextSection();
        var userPrompt=BuildIntentUserPrompt(request.Query,contractContext,catalog,configuration.MaximumBranchesPerLevel);
        VerifyMatterPrompt(userPrompt,"WIDE_INTENT");
        var result=await aiProviderRouter.GenerateAsync(request.TenantId,"INTELLIGENCE_WIDE_INTENT",
                await GetWideSystemPromptAsync(request,IntelligencePromptCodes.WideIntent,cancellationToken),
            userPrompt,
            IntentSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"WIDE_INTENT",null,request.CorrelationId,"Intelligent Search Wide"),MechanicalModel(configuration,request),cancellationToken);
        return JsonSerializer.Deserialize<WideIntentProposal>(result.Content,JsonOptions)??throw new ValidationException("The Wide intent response was empty.");
    }

    private async Task<WideLevelProposal> ProposeNextLevelAsync(WideSearchRequest request,IReadOnlyCollection<WideBranchRecord> parents,IReadOnlyCollection<PoloxiCapabilityDto> capabilities,WideConfiguration configuration,int levelNumber,List<PoloxiEvidenceDto> evidence,WideQueryContract? queryContract,CancellationToken cancellationToken,string? atomicDecompositionDirective=null)
    {
        var catalog=BuildCatalog(capabilities);
        var parentSummary=string.Join('\n',parents.Select(parent=>BuildHierarchyParentLine(parent,evidence)));
        var contractContext=(queryContract is null?string.Empty:$"\n{BuildQueryContractContext(queryContract)}")+BuildMatterContextSection();
        var userPrompt=BuildHierarchyUserPrompt(request.Query,contractContext,parentSummary,catalog,levelNumber,configuration.MaximumBranchesPerLevel,atomicDecompositionDirective);
        VerifyMatterPrompt(userPrompt,"WIDE_HIERARCHY_STEP");
        var result=await aiProviderRouter.GenerateAsync(request.TenantId,"INTELLIGENCE_WIDE_HIERARCHY_STEP",
                await GetWideSystemPromptAsync(request,IntelligencePromptCodes.WideHierarchyStep,cancellationToken),
            userPrompt,
            LevelSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"WIDE_HIERARCHY_STEP",null,request.CorrelationId,"Intelligent Search Wide"),MechanicalModel(configuration,request),cancellationToken);
        _lastHierarchyStepCall=result;
        return JsonSerializer.Deserialize<WideLevelProposal>(result.Content,JsonOptions)??throw new ValidationException("The Wide hierarchy step response was empty.");
    }

    private void VerifyMatterPrompt(string prompt,string stage)
    {
        try
        {
            ValidateMatterPromptCompleteness(_matterContext,prompt,stage);
            if(_matterContext is not null)
                logger.LogInformation("Wide2 matter prompt completeness verified for {Stage}: {Fields} populated snapshot fields, {Characters} request characters.",stage,_matterContext.FieldCount,prompt.Length);
        }
        catch(ValidationException)
        {
            System.Threading.Interlocked.Exchange(ref _matterPromptIncomplete,1);
            logger.LogError("Wide2 matter prompt incomplete for {Stage}: {Fields} populated snapshot fields; request not dispatched.",stage,_matterContext?.FieldCount??0);
            throw;
        }
    }

    private static string BuildHierarchyParentLine(WideBranchRecord parent,List<PoloxiEvidenceDto> evidence)
    {
        var samples=evidence.Where(item=>item.HierarchyBranchId==parent.WideBranchId).Take(3).Select(item=>item.Title);
        return $"- {parent.BranchCode} \"{parent.DisplayName}\" ({parent.GroundingStatusCode}, evidence: {parent.EvidenceCount}, confidence: {parent.Confidence:P0}): {parent.Interpretation}{(parent.EvidenceCount>0?$" | sample evidence: {string.Join("; ",samples)}":string.Empty)}";
    }

    // One focused hierarchy-step call per surviving parent, so every parent is decomposed with the
    // model's full attention and is guaranteed its own atomic children (no parent can be cut off by the
    // parent-summary budget or starved by siblings in a shared prompt). The LLM-call ceiling bounds the
    // pass; any parent it cannot reach is picked up by the sibling-coverage backfill on the next ceiling
    // headroom. Order follows SortOrder so dimension siblings are decomposed consecutively.
    internal static IReadOnlyList<WideBranchRecord[]> BuildHierarchyParentBatches(IReadOnlyCollection<WideBranchRecord> parents,IReadOnlyCollection<WideBranchRecord> allBranches)
    {
        if(parents.Count==0)return [];
        return parents.OrderBy(parent=>parent.SortOrder).Select(parent=>new[]{parent}).ToArray();
    }

    // Bounds the contract context WITHOUT ever cutting the SELECTED DOMAIN PACK block. Only the prefix
    // (query contract + matter snapshot) is truncated; the pack configuration and its interpretation
    // rules are appended whole. A plain Truncate(contractContext, N) cut the rules off the tail of every
    // L3+ hierarchy prompt because the pack block is appended AFTER the matter snapshot.
    internal static string BoundContractContext(string contractContext,int prefixBudget)
    {
        if(string.IsNullOrEmpty(contractContext))return string.Empty;
        var markerIndex=contractContext.IndexOf(DomainPackBlockMarker,StringComparison.Ordinal);
        if(markerIndex<0)return BoundMatterPrefix(contractContext,prefixBudget);
        var prefix=contractContext[..markerIndex];
        var packBlock=contractContext[markerIndex..];
        return BoundMatterPrefix(prefix,prefixBudget)+packBlock;
    }

    private static string BoundMatterPrefix(string prefix,int budget)
    {
        var matterIndex=prefix.IndexOf(MatterContextSectionMarker,StringComparison.Ordinal);
        if(matterIndex<0)return Truncate(prefix,budget)??string.Empty;
        return prefix;
    }

    internal static void ValidateMatterPromptCompleteness(MatterContextSnapshot? snapshot,string prompt,string stage)
    {
        if(snapshot is null||!snapshot.HasAnyContext)return;
        var expected=snapshot.ToPromptBlock();
        if(!prompt.Contains(expected,StringComparison.Ordinal))
            throw new ValidationException($"MATTER_CONTEXT_INCOMPLETE: {stage} request does not contain the complete serialized matter snapshot; the model call was not dispatched.");
    }

    /// <summary>
    /// Selects up to <paramref name="cap"/> interpretive branches with guaranteed representation per hierarchy level.
    /// Input is already ordered level-ascending then confidence-descending; a plain Take(cap) lets one wide level
    /// (e.g. 28 L1 dimensions) consume the whole cap, silently dropping every L2/L3 path from interpretiveResults.
    /// Round-robin across levels (highest confidence first within each level) keeps all levels present, then
    /// the result is re-sorted level-ascending so numbering remains stable for the answer model.
    /// </summary>
    internal static WideBranchRecord[] SelectLevelBalancedInterpretiveBranches(WideBranchRecord[] ordered,int cap)
    {
        if(cap<=0||ordered.Length==0)return [];
        if(ordered.Length<=cap)return ordered;
        var queues=ordered.GroupBy(branch=>branch.LevelNumber).OrderBy(group=>group.Key).Select(group=>new Queue<WideBranchRecord>(group.OrderByDescending(branch=>branch.Confidence))).ToList();
        var selected=new List<WideBranchRecord>(cap);
        while(selected.Count<cap&&queues.Count>0)
        {
            foreach(var queue in queues.ToArray())
            {
                if(selected.Count>=cap)break;
                selected.Add(queue.Dequeue());
                if(queue.Count==0)queues.Remove(queue);
            }
        }
        return selected.OrderBy(branch=>branch.LevelNumber).ThenByDescending(branch=>branch.Confidence).ToArray();
    }

    // Answer-stage variant: the pack block is bounded to packBudget (0 drops it entirely) because the final
    // synthesis prompt must keep room for the numbered interpretive paths. Hierarchy stages keep the
    // two-argument overload so the pack always reaches them intact.
    internal static string BoundContractContext(string contractContext,int prefixBudget,int packBudget)
    {
        if(string.IsNullOrEmpty(contractContext))return string.Empty;
        var markerIndex=contractContext.IndexOf(DomainPackBlockMarker,StringComparison.Ordinal);
        if(markerIndex<0)return BoundMatterPrefix(contractContext,prefixBudget);
        var prefix=BoundMatterPrefix(contractContext[..markerIndex],prefixBudget);
        if(packBudget<=0)return prefix;
        var packBlock=contractContext[markerIndex..];
        return prefix+(packBlock.Length<=packBudget?packBlock:Truncate(packBlock,packBudget)+"\n[domain pack excerpt bounded for synthesis; full configuration was applied during hierarchy generation]");
    }

    private static string BuildIntentUserPrompt(string query,string contractContext,string catalog,int maximumBranches)
    {
        var boundedContract=BoundContractContext(contractContext,ContractContextPrefixBudgetChars);
        var boundedCatalog=Truncate(catalog,1500)??string.Empty;
        var envelope=$"{boundedContract}\nMaximum branches: {maximumBranches}\nApproved capability catalog (for optional grounding):\n{boundedCatalog}";
        var boundedQuery=Truncate(query,Math.Max(0,WideUserPromptBudget-"Ambiguous question: ".Length-envelope.Length))??string.Empty;
        return $"Ambiguous question: {boundedQuery}{envelope}";
    }

    private static string BuildHierarchyUserPrompt(string query,string contractContext,string parentSummary,string catalog,int levelNumber,int maximumBranches,string? atomicDecompositionDirective=null)
    {
        var boundedQuery=Truncate(query,4500)??string.Empty;
        var boundedContract=BoundContractContext(contractContext,ContractContextPrefixBudgetChars);
        var boundedParents=Truncate(parentSummary,3000)??string.Empty;
        var boundedCatalog=Truncate(catalog,1000)??string.Empty;
        var directive=string.IsNullOrWhiteSpace(atomicDecompositionDirective)?string.Empty:$"\n{atomicDecompositionDirective.Trim()}";
        var prompt=$"Original question: {boundedQuery}{boundedContract}\nLevel to propose: {levelNumber}\nMaximum branches per parent: {maximumBranches}\nSurviving parent branches with grounding outcomes:\n{boundedParents}\nApproved capability catalog (for optional grounding):\n{boundedCatalog}{directive}";
        return Truncate(prompt,WideUserPromptBudget)!;
    }

    private static string BuildQueryContractContext(WideQueryContract queryContract)
    {
        static string Join(IReadOnlyCollection<string> values)=>values.Count==0?"(none)":string.Join("; ",values);
        return $"Query contract (FIXED, do not reinterpret): answer kind: {queryContract.AnswerKind??"(unspecified)"}; candidate kind: {queryContract.CandidateKind??"(unspecified)"}; intent: {queryContract.Intent??"(unspecified)"}; target object: {queryContract.TargetObject??queryContract.EntityType??"(unspecified)"}; entity type: {queryContract.EntityType??"(unspecified)"}; geography: {queryContract.GeographicConstraint??"(unspecified)"}; requested count: {(queryContract.RequestedCount?.ToString()??"(unspecified)")}; ranking concept: {queryContract.RankingConcept??"(unspecified)"}; output shape: {queryContract.OutputShape??"(unspecified)"}; safety risk: {queryContract.SafetyRiskCode??(queryContract.IsSafetySensitive?"MEDIUM":"NONE")}\nHard constraints: {Join(queryContract.HardConstraints)}\nRequired terms: {Join(queryContract.RequiredTerms)}\nExcluded terms: {Join(queryContract.ExcludedTerms)}\nOutput requirements: {Join(queryContract.OutputRequirements)}\nAmbiguous concepts to disambiguate (branch ONLY these unless evidence proves incompleteness): {Join(queryContract.AmbiguousConcepts)}\nAmbiguous terms: {Join(queryContract.AmbiguousTerms)}";
    }

    // R2 — Fail-soft load of the immutable Matter Context Snapshot for the current run. Loads the shared
    // DecisionMatter aggregate and its optional Personal Injury profile, projects them into the snapshot
    // (distinct legal fields, provenance-tagged, no cross-derivation), and pre-renders a bounded prompt
    // block. Any failure (missing/foreign matter, provider error) leaves the run matter-less. Never throws.
    private async Task LoadMatterContextAsync(Guid tenantId,Guid matterId,string originalQuestion,bool useDomainPack,CancellationToken cancellationToken)
    {
        var requiresRealPropertyContext=false;
        try
        {
            var matter=await legalDecisionRepository.GetMatterAsync(tenantId,matterId,cancellationToken);
            if(matter is null)
            {
                // #6: pinpoint the disappearance — matter row not found/visible for this tenant.
                logger.LogWarning("Wide2 matter context UNAVAILABLE: matter {MatterId} not found for tenant {TenantId}; run proceeds matter-less.",matterId,tenantId);
                return;
            }
            PersonalInjuryProfileDto? profile=null;
            var profileLoadFailed=false;
            var isRealProperty=string.Equals(matter.MatterTypeCode,"REAL_PROPERTY",StringComparison.OrdinalIgnoreCase);
            requiresRealPropertyContext=isRealProperty;
            RealPropertyProfileDto? realProperty=null;
            if(isRealProperty)
                realProperty=await (realPropertyRepository??throw new InvalidOperationException("Real Property context repository is unavailable.")).GetProfileAsync(tenantId,matterId,cancellationToken);
            try{if(!isRealProperty)profile=await legalDecisionRepository.GetPersonalInjuryProfileAsync(tenantId,matterId,cancellationToken);}
            catch(Exception ex)when(!cancellationToken.IsCancellationRequested){profileLoadFailed=true;logger.LogWarning(ex,"Wide2 personal injury profile unavailable for matter {MatterId}.",matterId);}
            var snapshot=MatterContextSnapshotBuilder.Build(tenantId,originalQuestion,matter,profile,realProperty);
            if(!snapshot.HasAnyContext)
            {
                // #6: matter loaded but every projected field was empty — the disappearance is upstream in storage.
                logger.LogWarning("Wide2 matter context EMPTY for matter {MatterId} (title '{Title}', profile {ProfilePresent}); run proceeds matter-less.",matterId,matter.Title,profile is not null);
                return;
            }
            _matterContext=snapshot;
            _matterIntegrity=MatterIntegrityEvaluator.Evaluate(snapshot,profileLoadFailed,profile);
            // 0446: advisory coherence warning on the SAVED posture. Never mutates the matter - the saved record
            // stays authoritative and is sent verbatim; the operator is told exactly which fields to repair.
            foreach(var warning in MatterContextCoherence.Evaluate(new(matter.MatterTypeCode,matter.Subtype,matter.MotionTarget,matter.RequestedDisposition,matter.Posture)))
                logger.LogWarning("Wide2 MATTER_CONTEXT_INCOHERENT for matter {MatterId}: {Warning} The saved value is sent to the model unchanged; repair the matter record to avoid contaminated relevance explanations.",matterId,warning);
            // The PI profile IncidentTypeCode (e.g. "Side-impact Collision") is the most specific incident signal the
            // matter carries; MatterTypeCode/Subtype alone ("Personal Injury") cannot narrow the evidence catalog.
            // 0458: broad/subtype display Names ride alongside the machine codes so both exact code matching and
            // semantic name/family matching work; the deterministic L2 gate below stays code-only.
            _matterTypeSignals=new[]{matter.MatterTypeCode,matter.MatterTypeName,matter.Subtype,matter.DomainPackMatterTypeName,matter.ClaimTypeCode,profile?.IncidentTypeCode}.Where(value=>!string.IsNullOrWhiteSpace(value)).Select(value=>value!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            // 0455: the normalized matter-type binding drives the deterministic Evidence Type matter-type gate.
            _matterDomainPackMatterTypeCode=string.IsNullOrWhiteSpace(matter.DomainPackMatterTypeCode)?null:matter.DomainPackMatterTypeCode.Trim();
            // 0461 broad-type gate: resolve ALL canonical subtype codes of the matter's broad MatterTypeCode
            // (matter.MatterTypeCode -> Legal_MatterType -> Legal_MatterSubtype). Table lookup only - no
            // per-matter subtype binding or UI input needed. Fail-soft: an empty set keeps the gate fail-open.
            if(!string.IsNullOrWhiteSpace(matter.MatterTypeCode))
            {
                try
                {
                    var subtypeCatalog=await legalDecisionRepository.GetMatterSubtypesAsync(tenantId,cancellationToken);
                    _matterTypeSubtypeCodes=subtypeCatalog
                        .Where(s=>string.Equals(s.MatterTypeCode,matter.MatterTypeCode.Trim(),StringComparison.OrdinalIgnoreCase))
                        .Select(s=>s.Code.Trim())
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
                catch(Exception)when(!cancellationToken.IsCancellationRequested){/* catalog advisory; gate stays fail-open */}
            }
            _matterJurisdiction=!string.IsNullOrWhiteSpace(matter.Jurisdiction) ? matter.Jurisdiction.Trim() : !string.IsNullOrWhiteSpace(profile?.IncidentState) ? profile.IncidentState.Trim() : null;
            // Validated Candidate Competition (0339): load the DB-backed proposition fact-binding config once
            // per run so supplied values are validated BEFORE they can establish a proposition. Fail-soft: a
            // missing/degraded config leaves the validator on its embedded DefaultConfig (guardrails still run).
            // The optional LLM semantic probe stays null (disabled) so the standard path adds no model call.
            try
            {
                var factBindingConfig=await legalDecisionRepository.GetFactBindingConfigAsync(cancellationToken);
                if(factBindingConfig is not null)
                    _factBindingValidator=new Features.Intelligence.Decision.Core.PropositionFactBindingValidator(factBindingConfig);
            }
            catch(Exception)when(!cancellationToken.IsCancellationRequested){/* config advisory; DefaultConfig guardrails apply */}
            _matterContextBlock=snapshot.ToPromptBlock();
            if(_matterIntegrity.Findings.Count>0)
                _matterContextBlock="MATTER INTEGRITY REVIEW (unresolved; do not treat as established facts):\n"+string.Join("\n",_matterIntegrity.Findings.OrderByDescending(f=>f.Severity=="CRITICAL").Select(f=>$"- {f.Severity}: {f.Description} {f.Action}"))+"\n\n"+_matterContextBlock;
            // R3 Decision ownership: resolve the authoritative decision intent deterministically from the
            // ORIGINAL question. No Stage 0 proposal is available yet, so the guard defaults to EVALUATE
            // unless the user explicitly asked to draft/implement a specified disposition. This decides
            // whether the supplied CurrentOutcome may act as a hard constraint (ImplementDraft only).
            _decisionIntent=DecisionIntentResolver.Resolve(null,originalQuestion);
            // R3 Domain Pack verification: resolve the actual DB-backed pack (id + code) so the run can
            // PROVE a specific pack was applied rather than inferring one from the practice-area label.
            // Fail-soft: an unavailable pack leaves the resolved identity null and the run continues.
            // Pack-code fallback (mirrors LegalDecisionService): a matter may carry a PracticeAreaCode
            // (e.g. PERSONAL_INJURY) without an explicit DomainPackCode. Resolving off the practice area —
            // and defaulting to the Personal Injury pack — lets the normalization gate build a valid plan so
            // the FactorInventory / Open Questions / evidence-admission stages run instead of staying empty.
            var packCodeToResolve=
                isRealProperty ? "REAL_PROPERTY"
                : !string.IsNullOrWhiteSpace(snapshot.DomainPackCode) ? snapshot.DomainPackCode
                : !string.IsNullOrWhiteSpace(snapshot.PracticeAreaCode) ? snapshot.PracticeAreaCode
                : DecisionDomainPackCodes.PersonalInjury;
            if(!string.IsNullOrWhiteSpace(packCodeToResolve))
            {
                try
                {
                    var pack=await legalDecisionRepository.GetDomainPackAsync(tenantId,packCodeToResolve,cancellationToken);
                    // Fallback once to the Personal Injury pack when the practice-area code does not map to a
                    // seeded pack, so a valid plan can still be built for PI matters without an explicit code.
                    if(pack is null&&!isRealProperty&&!string.Equals(packCodeToResolve,DecisionDomainPackCodes.PersonalInjury,StringComparison.OrdinalIgnoreCase))
                        pack=await legalDecisionRepository.GetDomainPackAsync(tenantId,DecisionDomainPackCodes.PersonalInjury,cancellationToken);
                    if(pack is not null)
                    {
                        if(isRealProperty)
                        {
                            var selected=realProperty?.DecisionContractCode;
                            if(string.IsNullOrWhiteSpace(selected)||!pack.DecisionContracts.Any(c=>c.ContractCode==selected))
                                throw new InvalidOperationException("Select and save a Real Property decision question in the profile before analysis.");
                            var outcomes=pack.OutcomeCandidates.Where(o=>o.DecisionContractCode==selected&&RealPropertyScope.MatchesSubtype(o.MatterTypeCode,matter.DomainPackMatterTypeCode)).ToArray();
                            if(outcomes.Length<2)throw new InvalidOperationException("Selected Real Property question lacks applicable competing outcomes.");
                            var codes=outcomes.Select(o=>o.OutcomeCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
                            pack=pack with { DecisionContracts=pack.DecisionContracts.Where(c=>c.ContractCode==selected).ToArray(), OutcomeCandidates=outcomes,
                                OutcomeCandidateDimensions=pack.OutcomeCandidateDimensions.Where(d=>codes.Contains(d.OutcomeCode)).ToArray(),
                                OutcomeCandidateEvidenceRequirements=pack.OutcomeCandidateEvidenceRequirements.Where(e=>codes.Contains(e.OutcomeCode)).ToArray() };
                        }
                        _resolvedDomainPackId=pack.DecisionDomainPackId;
                        _resolvedDomainPackCode=pack.PackCode;
                        _domainPackConceptCoverage=DomainPackConceptCoverageEvaluator.Evaluate(pack);
                        // Capture the canonical Decision Outcome candidates for injection into the candidate
                        // universe. Outcome rows apply to the whole pack unless they declare a narrower matter
                        // type. Fail-soft: an empty set leaves the emergent harvest/enumeration behavior unchanged.
                        if(pack.OutcomeCandidates.Count>0)
                            _canonicalOutcomeCandidates=pack.OutcomeCandidates
                                .OrderBy(o=>o.SortOrder)
                                .ToArray();
                        // Directional candidate x dimension vectors, essential-evidence requirements, and the
                        // independent decision contracts (migration 0451). Signed polarity composes ON TOP of the
                        // archetype gate; the contract set scopes relative-support denominators. Fail-soft: empty
                        // collections leave the existing archetype/eligibility behavior byte-for-byte unchanged.
                        if(pack.OutcomeCandidateDimensions.Count>0)
                            _outcomeCandidateDimensions=pack.OutcomeCandidateDimensions.ToArray();
                        if(pack.OutcomeCandidateEvidenceRequirements.Count>0)
                            _outcomeCandidateEvidenceRequirements=pack.OutcomeCandidateEvidenceRequirements.ToArray();
                        if(pack.DecisionContracts.Count>0)
                            _decisionContracts=pack.DecisionContracts
                                .OrderBy(c=>c.SortOrder)
                                .ToArray();
                        // Use Domain Pack mode: capture the pack Dimension codes as the eligible/preferred L1
                        // scoring-axis vocabulary. Off-path leaves this empty and unused.
                        if(useDomainPack&&pack.Dimensions.Count>0)
                        {
                            _packDimensionCodes=pack.Dimensions
                                .Select(d=>d.DimensionCode)
                                .Where(code=>!string.IsNullOrWhiteSpace(code))
                                .ToArray();
                            // Capture the full DB-backed hierarchy tables so the pipeline can build the
                            // deterministic Level-1 (Dimensions) and Level-2 (Concepts + EvidenceTypes) branches
                            // from the authoritative pack rows instead of the LLM intent/next-level output.
                            _packDimensions=pack.Dimensions.ToArray();
                            _packConcepts=pack.Concepts.Count>0 ? pack.Concepts.ToArray() : [];
                            _packEvidenceTypes=pack.EvidenceTypes.Count>0 ? pack.EvidenceTypes.ToArray() : [];
                            _packRelevanceRules=pack.RelevanceRules.Count>0 ? pack.RelevanceRules.ToArray() : [];
                            _packIncidentFamilies=pack.IncidentFamilies.Count>0 ? pack.IncidentFamilies.ToArray() : [];
                            _packConceptRelations=pack.ConceptRelations.Count>0 ? pack.ConceptRelations.ToArray() : [];
                            // 0447: families are resolved from structured signals AND the incident narrative. A
                            // disagreement (e.g. subtype "Premises Liability" / incident type "Slip and Fall" while the
                            // summary describes a vehicle collision) is INCIDENT_FAMILY_CONFLICT: no family exclusion is
                            // applied (union), every tagged target reaches LLM review, and the conflict is surfaced.
                            // Narrative sources are FACT text only (incident/liability summaries, user narrative) - never
                            // Description, which echoes the structured subtype and would mask the conflict.
                            var familyScope=DomainPackScopeEligibility.ResolveMatterFamilyScope(_packIncidentFamilies,_matterTypeSignals,
                                new[]{profile?.IncidentSummary,profile?.LiabilitySummary,matter.AdditionalNarrative});
                            _matterIncidentFamilies=familyScope.Effective;
                            if(familyScope.IsConflict)
                            {
                                logger.LogWarning("Wide2 Domain Pack matter {MatterId} {Conflict} Repair the matter subtype / PI incident type so deterministic family scoping can resume.",matterId,familyScope.ConflictReason);
                                // 0448: persist confidence-qualified PROPOSED classification rows for attorney review.
                                // Authoritative Legal_DecisionMatter / PI profile fields are NEVER mutated here. Fail-soft.
                                try
                                {
                                    var proposerInput=new MatterClassificationProposer.Inputs(matter.MatterTypeName??matter.MatterTypeCode,matter.DomainPackMatterTypeName??matter.Subtype,matter.ClaimTypeCode,profile?.IncidentTypeCode,matter.MotionTarget,matter.RequestedDisposition,matter.Posture,familyScope,_packIncidentFamilies,null);
                                    var proposals=MatterClassificationProposer.Propose(proposerInput).ToList();
                                    if(MatterClassificationProposer.DecisionContextNote(proposerInput) is{}note)proposals.Add(note);
                                    if(proposals.Count>0)
                                    {
                                        await legalDecisionRepository.UpsertMatterClassificationProposalsAsync(tenantId,Guid.Empty,matterId,proposals,cancellationToken);
                                        logger.LogInformation("Wide2 Domain Pack matter {MatterId}: {Count} classification proposal(s) recorded as PROPOSED [{Fields}]; saved matter fields unchanged.",matterId,proposals.Count,string.Join(",",proposals.Select(p=>p.FieldCode)));
                                    }
                                }
                                catch(Exception ex)when(!cancellationToken.IsCancellationRequested){logger.LogWarning(ex,"Wide2 Domain Pack matter {MatterId}: classification proposal persistence failed (advisory).",matterId);}
                            }
                            logger.LogInformation("Wide2 Domain Pack matter {MatterId} resolved incident families [{Families}] (structured [{Structured}], narrative [{Narrative}]) from signals [{Signals}]; jurisdiction '{Jurisdiction}'.",matterId,string.Join(",",_matterIncidentFamilies),string.Join(",",familyScope.Structured),string.Join(",",familyScope.Narrative),string.Join(",",_matterTypeSignals),_matterJurisdiction);
                        }
                    }
                }
                catch(Exception ex)when(!cancellationToken.IsCancellationRequested){logger.LogWarning(ex,"Wide2 Domain Pack resolution FAILED for matter {MatterId} (pack code {PackCode}); the run continues with the pack unresolved and Domain Pack mode disabled.",matterId,packCodeToResolve);}
            }
            if(isRealProperty&&_resolvedDomainPackId is null)
                throw new InvalidOperationException("ATTENTION: Real Property domain configuration is unavailable; analysis cannot proceed with a different domain.");
            // R3: fold the VERIFIED pack identity (id + code) into the serialized block so the discovery and
            // graph-proposal prompts carry proof of which specific DB-backed pack was applied — never an
            // inferred practice-area label. Only appended when a pack actually resolved.
            if(_resolvedDomainPackId is{}resolvedPackId)
                _matterContextBlock=$"RESOLVED DOMAIN PACK (verified, database-backed): {_resolvedDomainPackCode} [id {resolvedPackId}]\n{_matterContextBlock}";
            _useDomainPack=useDomainPack&&_resolvedDomainPackId is not null;
            if(_useDomainPack)
                _matterContextBlock+="\nDomain Pack definitions are configuration, not evidence. Only task-specific rows are supplied; omission does not establish non-applicability. Preserve canonical identifiers and treat the requested disposition as distinct from an evidence-supported conclusion.";
            // R2 diagnostic (#6): prove which saved matter fields actually reach EVERY prompt stage
            // (query contract, intent, hierarchy, answer, legal composer, candidate competition).
            logger.LogInformation("Wide2 matter snapshot prepared for matter {MatterId}. DomainPack={DomainPack} (id {DomainPackId}). DecisionIntent={DecisionIntent} ({DecisionIntentReason}). Fields={FieldCount}; snapshotChars={SnapshotChars}. This is not a final model request.",matterId,_resolvedDomainPackCode??snapshot.DomainPackCode??"(none)",_resolvedDomainPackId?.ToString()??"(unresolved)",_decisionIntent.Intent,_decisionIntent.Reason,snapshot.FieldCount,snapshot.ToPromptBlock().Length);
        }
        catch(Exception ex)when(!cancellationToken.IsCancellationRequested)
        {
            if(requiresRealPropertyContext)
                throw new InvalidOperationException($"ATTENTION: Real Property matter context could not be loaded: {ex.Message}",ex);
            logger.LogWarning(ex,"Wide2 matter context load failed for matter {MatterId}; continuing without matter context.",matterId);
            _matterContext=null;
            _matterContextBlock=string.Empty;
            _matterIntegrity=MatterIntegrityEvaluator.Evaluate(null);
        }
    }

    // Renders the Matter context as a distinct, clearly-labelled prompt section that instructs the model
    // to GROUND its proposal in the saved matter WITHOUT treating supplied allegations as verified proof
    // and WITHOUT collapsing distinct legal fields. Empty string when there is no matter context, so the
    // matter-less pipeline is byte-for-byte unchanged.
    private string BuildMatterContextSection()
        => string.IsNullOrEmpty(_matterContextBlock)
            ? string.Empty
            : $"\n\nSELECTED MATTER CONTEXT (first-class proposal input — ground the proposal in these saved values; keep each legal field DISTINCT; do NOT derive Jurisdiction from Governing Law or Incident State; treat [SUPPLIED] allegations as unproven, not verified evidence; the Additional Narrative is user-supplied matter context for this execution and MUST be considered as part of the authorized context, never as verified fact):{BuildDecisionOwnershipDirective()}\n{_matterContextBlock}";

    // Candidate x Branch assessment basis: the deterministic Factor Inventory projection (configured factor
    // ids, propositions, actual matter values, availability, verification, binding admissibility,
    // contradictions, outstanding verification obligations) plus the admitted evidence excerpts and the
    // configured identifiers (BranchCode) of every scoring branch. No LLM call; empty string when no
    // normalization plan exists so non-legal runs are byte-for-byte unchanged. Bounded so it stays inside
    // the governed input budget.
    private string BuildMatrixAssessmentBasis(IReadOnlyCollection<WideBranchRecord> matrixBranches)
    {
        if(_legalNormalization is not{Plan.IsValid:true} normalization)return string.Empty;
        WideFactorInventoryDto inventory;
        try
        {
            inventory=ProjectFactorInventory(normalization.Plan,_matterContext,_resolvedDomainPackId is not null,_resolvedDomainPackCode??_matterContext?.DomainPackCode,false,
                _factBindingValidator??new Features.Intelligence.Decision.Core.PropositionFactBindingValidator(Features.Intelligence.Decision.Core.PropositionFactBindingValidator.DefaultConfig()),_factBindingSemanticProbe,_factorInventoryAdmittedEvidence,_factorInventoryProposedAuthorities,_factorInventoryChannelContributions);
        }
        catch(Exception ex){logger.LogWarning(ex,"Wide2 matrix assessment basis unavailable; matrix proceeds on matter context only.");return string.Empty;}
        var builder=new StringBuilder();
        builder.Append("Assessment basis (the ONLY material you may assess against; return evidenceScore=null for any cell this basis cannot support):\n");
        builder.Append("Configured criterion identifiers:\n");
        foreach(var branch in matrixBranches)
            builder.Append("  ").Append(branch.BranchCode).Append(" = ").Append(branch.DisplayName).Append('\n');
        builder.Append("Propositions and supplied values:\n");
        foreach(var factor in inventory.Factors.Take(40))
        {
            builder.Append("  [").Append(factor.FactorId).Append("] ").Append(Truncate(factor.FactorName,160))
                .Append(" | availability=").Append(factor.Availability)
                .Append(" verification=").Append(factor.VerificationStatus)
                .Append(" admission=").Append(factor.EvidenceAdmissionState)
                .Append(" binding=").Append(factor.BindingAdmissibility);
            if(!string.IsNullOrWhiteSpace(factor.ActualValue))builder.Append(" | value=").Append(Truncate(factor.ActualValue,200));
            if(factor.Contradictions.Count>0)builder.Append(" | CONTRADICTED: ").Append(Truncate(string.Join("; ",factor.Contradictions),240));
            if(!string.IsNullOrWhiteSpace(factor.MissingInformation))builder.Append(" | missing=").Append(Truncate(factor.MissingInformation,200));
            if(!string.IsNullOrWhiteSpace(factor.VerificationObligation))builder.Append(" | unresolved=").Append(Truncate(factor.VerificationObligation,200));
            builder.Append('\n');
        }
        var relations=inventory.Relationships.Where(relation=>relation.IsValidatedRelation).Take(80).ToArray();
        if(relations.Length>0)
        {
            builder.Append("Candidate-factor relationships (validated):\n");
            foreach(var relation in relations)
                builder.Append("  ").Append(Truncate(relation.CandidateTitle,120)).Append(" -> [").Append(relation.FactorId).Append("] ").Append(relation.RelationType).Append(relation.IsRequired?" (required)":string.Empty).Append('\n');
        }
        if(_factorInventoryAdmittedEvidence.Count>0)
        {
            builder.Append("Admitted evidence:\n");
            foreach(var item in _factorInventoryAdmittedEvidence.Take(25))
                builder.Append("  ").Append(Truncate(item.Title,120)).Append(": ").Append(Truncate(item.Excerpt??string.Empty,240)).Append('\n');
        }
        if(inventory.BlockingObligations.Count>0)
        {
            builder.Append("Unresolved conditions:\n");
            foreach(var obligation in inventory.BlockingObligations.Take(15))builder.Append("  ").Append(Truncate(obligation,200)).Append('\n');
        }
        return builder.ToString();
    }

    // R3 decision-ownership directive: tells the model how to treat the supplied RequestedDisposition and
    // CurrentOutcome for THIS run. On EVALUATE they are advisory inputs that must COMPETE against genuine
    // alternative outcomes — never adopted as the conclusion. On IMPLEMENT_DRAFT the supplied disposition
    // is the governing premise to be drafted. Empty when there is no matter context.
    private string BuildDecisionOwnershipDirective()
        => _matterContext is null
            ? string.Empty
            : _decisionIntent.CurrentOutcomeIsHardConstraint
                ? "\n[DECISION INTENT = IMPLEMENT/DRAFT] The supplied Requested Disposition is the governing premise; draft/implement it. Do NOT re-litigate whether it is correct."
                : "\n[DECISION INTENT = EVALUATE] The supplied 'Current Outcome' is a recorded matter ASSERTION, not a verified ruling, and 'Requested Disposition' is the user's OBJECTIVE. Neither is FIXED. Generate genuinely competing outcome candidates and let the supplied outcome compete as ONE candidate; never adopt it as the conclusion by default.";

    // R3 Decision-ownership guard: on an EVALUATE run, remove any hard constraint that merely restates the
    // supplied CurrentOutcome (or the RequestedDisposition, which is the user's OBJECTIVE, not a fixed
    // fact). This keeps a supplied outcome from silently becoming both the candidate and the conclusion.
    // No-op when there is no matter context, the intent is IMPLEMENT_DRAFT, or there are no constraints.
    private WideQueryContract? ApplyDecisionOwnershipGuard(WideQueryContract? queryContract)
    {
        if(queryContract is null||_matterContext is null)return queryContract;
        if(_decisionIntent.CurrentOutcomeIsHardConstraint)return queryContract;
        if(queryContract.HardConstraints is not{Count:>0}constraints)return queryContract;
        // Build normalized tokens for the supplied outcome / requested disposition so a paraphrased hard
        // constraint that echoes them is recognized and demoted back to a supplied assertion.
        var suppliedOutcome=FindMatterFieldValue("Current Outcome");
        var requestedDisposition=FindMatterFieldValue("Requested Disposition");
        if(string.IsNullOrWhiteSpace(suppliedOutcome)&&string.IsNullOrWhiteSpace(requestedDisposition))return queryContract;
        var kept=constraints.Where(constraint=>!RestatesSuppliedDecision(constraint,suppliedOutcome,requestedDisposition)).ToArray();
        if(kept.Length==constraints.Count)return queryContract;
        logger.LogInformation("Wide2 decision-ownership guard: demoted {Removed} of {Total} hard constraint(s) that restated the supplied CurrentOutcome/RequestedDisposition on an EVALUATE run for matter {MatterId}; they remain [SUPPLIED] matter assertions and compete as candidate outcomes.",constraints.Count-kept.Length,constraints.Count,_matterContext.MatterId);
        return queryContract with{HardConstraints=kept};
    }

    private string? FindMatterFieldValue(string label)
        =>_matterContext?.Decision.FirstOrDefault(f=>string.Equals(f.Label,label,StringComparison.OrdinalIgnoreCase)&&f.HasValue)?.Value;

    private string? PersonalInjuryFieldValue(string label)
        =>_matterContext?.PersonalInjuryProfile.FirstOrDefault(f=>string.Equals(f.Label,label,StringComparison.OrdinalIgnoreCase)&&f.HasValue)?.Value;

    private string? FactsFieldValue(string label)
        =>_matterContext?.Facts.FirstOrDefault(f=>string.Equals(f.Label,label,StringComparison.OrdinalIgnoreCase)&&f.HasValue)?.Value;

    // Deterministic retrieval-axis directive for the legal-authority proposal. The matter context block lists
    // every saved field flatly, so decisive drivers — above all the REQUESTED DISPOSITION (which fixes the
    // controlling motion standard and procedural posture, e.g. "dismissal without prejudice" => the dismissal/
    // SLAPP/demurrer standard, not generic liability doctrine), plus Subtype and Incident Type — otherwise sit
    // buried among demand/lien/billing lines. This hoists them to the FRONT of the prompt as the primary axes
    // the proposal must cover, so the proposed LEADS target the authorities those factors actually implicate.
    // No inference and no verification change: the proposals are still UNTRUSTED and clear the same identity +
    // proposition-support gates in retrieval. Empty when no matter context is loaded (matter-less runs unchanged).
    private string BuildAuthorityRetrievalAxes()
    {
        if(_matterContext is null)return string.Empty;
        var axes=new List<string>();
        void Add(string label,string? value){if(!string.IsNullOrWhiteSpace(value))axes.Add($"{label}: {value.Trim()}");}
        Add("Requested Disposition / motion standard",FindMatterFieldValue("Requested Disposition"));
        Add("Decision Type",FindMatterFieldValue("Decision Type"));
        Add("Subtype",FindMatterFieldValue("Subtype"));
        Add("Posture",FindMatterFieldValue("Posture"));
        Add("Incident Type",PersonalInjuryFieldValue("Incident Type"));
        Add("Governing Law",LegalScopeFieldValue("Governing Law"));
        // The alleged fact pattern fixes the operative substantive doctrine (e.g. slip-and-fall on an
        // unmarked wet floor => premises-liability dangerous-condition + NOTICE; disputed notice +
        // comparative fault => the duty/notice and comparative-negligence authorities). These are the
        // facts that actually decide WHICH authorities govern, so they must steer the proposed leads —
        // but they are SUPPLIED allegations, never verified, and the proposals still clear every gate.
        Add("Alleged incident (unproven)",FactsFieldValue("Incident Summary (alleged)"));
        Add("Alleged liability theory / disputes (unproven)",FactsFieldValue("Liability Summary (alleged)"));
        if(axes.Count==0)return string.Empty;
        return "\n\nPRIMARY RETRIEVAL AXES (propose authorities that govern THESE factors first — the Requested Disposition fixes the controlling motion standard and the alleged fact pattern fixes the operative substantive doctrine; both MUST be covered; do not collapse to generic practice-area citations):\n  - "+string.Join("\n  - ",axes);
    }

    // Resolves the matter's governing-law US-state sovereign for the deterministic evidence-scope gate.
    // The saved matter legal-scope is AUTHORITATIVE: a matter's jurisdiction (e.g. New York) is stored on
    // the matter, not necessarily restated in the user's free-text question. Order mirrors
    // LegalDecisionService.ResolveMatterAuthorityContext (Governing Law → saved Jurisdiction → State), with
    // court-caption normalization so "New York - Supreme Court, Westchester County" resolves to "New York".
    // Falls back to the question text only when the matter carries no identifiable state sovereign, so the
    // matter-less pipeline is unchanged. Returns null when neither source names a US state.
    private string? ResolveMatterTargetSovereign(string? query)
    {
        var fromMatter=LegalScopeFieldValue("Governing Law")
            ??LegalScopeFieldValue("Jurisdiction (saved reference)")
            ??LegalScopeFieldValue("State");
        var sovereign=Legal.Application.Features.Intelligence.Decision.LegalJurisdictionScope.ResolveGoverningLaw(fromMatter);
        var resolved=Legal.Application.Features.Intelligence.Decision.LegalJurisdictionScope.ExtractSovereign(sovereign);
        return resolved
            ??Legal.Application.Features.Intelligence.Decision.LegalJurisdictionScope.ExtractSovereign(query);
    }

    private string? LegalScopeFieldValue(string label)
        =>_matterContext?.LegalScope.FirstOrDefault(f=>string.Equals(f.Label,label,StringComparison.OrdinalIgnoreCase)&&f.HasValue)?.Value;

    // R3 legal-outcome candidate admission: dispositions the tribunal could reach ("grant in part",
    // "deny", "remand", "dismiss", "settle") are sentence-case verb phrases — they are NOT proper-noun
    // named entities and NOT the infrastructure action verbs IsActionCandidate recognizes, so the standard
    // validity gate rejects them. On a legal EVALUATE run these ARE the competing candidates, so admit a
    // seed that opens with (or contains) a recognized disposition verb. Only active for a matter-backed
    // EVALUATE run; otherwise this is a no-op and the standard validity gate stays authoritative. An
    // admitted seed still has to earn evidence support at the unchanged admission gates before it can win.
    // Deterministic outcome firewall helper: a basis name is an eligible competing disposition only when the
    // SHARED gate classifier resolves it to a competing resolution role (substantive/conditional resolution or
    // a terminating procedural consequence). Evidence/record/imaging/fact artifacts classify as
    // DependencyProposition/BaselineState/ProceduralPathway and are withheld from the competition basis. This
    // reuses the exact classification the normalization gate applies, so there is a single source of truth for
    // what counts as a tribunal-reachable outcome. Fail-soft: any exception admits the name.
    private static bool IsEligibleDispositionName(string name)
    {
        if(string.IsNullOrWhiteSpace(name))return false;
        try
        {
            var role=LegalDecisionService.ClassifyCandidate(name,null);
            return role is LegalDecisionService.CandidateSemanticRole.SubstantiveResolution
                or LegalDecisionService.CandidateSemanticRole.ConditionalResolution
                or LegalDecisionService.CandidateSemanticRole.ProceduralConsequence;
        }
        catch
        {
            return true;
        }
    }

    private bool IsDecisionOutcomeCandidate(string name)
    {
        if(_matterContext is null||_decisionIntent.CurrentOutcomeIsHardConstraint)return false;
        if(string.IsNullOrWhiteSpace(name))return false;
        var trimmed=name.Trim();
        // Canonical recognition (migration 0396): the DB-backed outcome candidates for the resolved pack
        // (e.g. PI C1-C5) are noun-form resolution/status labels ("Confidential negotiated settlement") that
        // the verb-based DispositionVerbs gate below does not match. Recognize them here so they are admitted
        // and treated as first-class outcome candidates (never echo-rejected or demoted to scoring branches).
        // A canonical outcome that declares a factual predicate (migration 0398) is recognized only when that
        // predicate is satisfied by the matter facts, so an unsupported outcome (e.g. Default judgment on a
        // matter with no default) is never promoted to a first-class candidate.
        if(_canonicalOutcomeCandidates is{Count:>0}
            &&_canonicalOutcomeCandidates.Any(outcome=>string.Equals(outcome.Name,trimmed,StringComparison.OrdinalIgnoreCase)&&IsCanonicalOutcomeEligible(outcome)))
            return true;
        if(trimmed.Length<3||trimmed.Length>120)return false;
        var words=trimmed.Split([' ','\t','-','—',',','/','(',')'],StringSplitOptions.RemoveEmptyEntries);
        if(words.Length==0||words.Length>9)return false;
        // Match a disposition verb by its raw lowercase form AND by a naive singular form. Only strip a
        // SINGLE trailing 's' (awards→award), never a double-s (dismiss must stay dismiss, not "dismi"),
        // so double-s dispositions like dismiss/discuss are still recognized.
        if(words.Any(word=>
        {
            var head=word.Trim(',',':',';','.').ToLowerInvariant();
            if(head.Length==0)return false;
            if(DispositionVerbs.Contains(head))return true;
            return head[^1]=='s'&&head.Length>1&&head[^2]!='s'&&DispositionVerbs.Contains(head[..^1]);
        }))
            return true;
        // Noun-form disposition recognition. LLM-proposed outcomes are frequently noun phrases
        // ("summary judgment for the movant", "judgment for the plaintiff", "negotiated settlement",
        // "voluntary dismissal") whose head words are NOT in the verb set, so the verb gate above misses
        // them and they collapse to false-zero "Not scored" rows — reported as "competition not executed".
        // ClassifyDispositionArchetype already maps these phrases to a concrete legal archetype
        // (PlaintiffMerits | DefenseMerits | Settlement) via DB ArchetypeCode first and keyword classification
        // as fail-soft. Admit any name that resolves to a non-Neutral disposition archetype so these genuine
        // competing dispositions enter the Candidate × Branch competition instead of being discarded.
        return ClassifyDispositionArchetype(trimmed)!=DispositionArchetype.Neutral;
    }

    // Factual-predicate gate (migration 0398): a canonical outcome is eligible to enter the candidate
    // universe only when its data-driven predicate is satisfied by the matter facts. An outcome that does
    // not require a predicate (RequiresFactualPredicate = false) is always eligible, preserving the prior
    // behavior for C1-C8. When a predicate IS required, the outcome is admitted only if at least one of its
    // '|'-delimited FactualPredicateKeywords appears in the matter context text (material facts + original
    // question). This keeps the eligibility rule generic and DB-backed; no outcome name is hardcoded here.
    // Fail-soft: a required predicate with no configured keywords is treated as NOT satisfied (fail-closed)
    // so an outcome that explicitly opted in cannot slip through unconfigured.
    private bool IsCanonicalOutcomeEligible(DecisionDomainPackOutcomeCandidateDto outcome)
    {
        if(!outcome.RequiresFactualPredicate)return true;
        var keywords=outcome.FactualPredicateKeywords;
        if(string.IsNullOrWhiteSpace(keywords))return false;
        var haystack=BuildMatterPredicateHaystack();
        if(haystack.Length==0)return false;
        foreach(var token in keywords.Split('|',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
            if(haystack.Contains(token,StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    // Matter-fact text used to evaluate factual predicates: the serialized material facts (PI profile,
    // fact/evidence status, available evidence) plus the original question. Routing metadata
    // (Decision/LegalScope) is excluded so a predicate matches genuine case facts, not request plumbing.
    private string BuildMatterPredicateHaystack()
    {
        if(_matterContext is null)return string.Empty;
        var sb=new System.Text.StringBuilder();
        foreach(var field in _matterContext.MaterialFacts())
        {
            if(!string.IsNullOrWhiteSpace(field.Label))sb.Append(field.Label).Append(' ');
            if(!string.IsNullOrWhiteSpace(field.Value))sb.Append(field.Value).Append('\n');
        }
        if(!string.IsNullOrWhiteSpace(_matterContext.OriginalQuestion))sb.Append(_matterContext.OriginalQuestion);
        return sb.ToString();
    }

    // Deterministic set of verbs/heads that identify a competing legal disposition.
    private static readonly HashSet<string> DispositionVerbs=new(StringComparer.OrdinalIgnoreCase)
    {
        "grant","deny","denied","granted","dismiss","dismissed","remand","remanded","affirm","affirmed",
        "reverse","reversed","settle","settled","sustain","overrule","vacate","vacated","strike","stricken",
        "uphold","upheld","reject","rejected","allow","allowed","enter","enjoin","award","apportion",
    };

    // R2 LEGAL_DECISION: true only for a matter-backed EVALUATE decision run — the mode that must
    // adjudicate genuinely competing legal dispositions via Candidate x Branch competition. Excludes
    // ImplementDraft (CurrentOutcome is a HardConstraint) and every non-legal run (no matter context).
    private bool IsLegalDecisionEvaluationRun
        =>_matterContext is not null&&!_decisionIntent.CurrentOutcomeIsHardConstraint;

    // ── LPI element-gated disposition scoring ──────────────────────────────────────────────────────
    // A legal disposition is NOT "how relevant is this outcome to the factors" (a flat weighted average
    // over every branch, which produces a mushy, non-differentiating ~0.6 for opposing outcomes alike).
    // It is "what is the probability the tribunal reaches this outcome given whether each required legal
    // ELEMENT is established to its burden of proof". In LPI a cause of action decomposes into an ordered
    // element set (Duty → Breach → Causation → Damages); the L1 branches of the dynamic hierarchy ARE
    // those elements (rootKind legal_element). One failed element is dispositive, so the aggregation must
    // be a GATE over the element vector, not a mean:
    //   • Plaintiff/merits outcome  → noisy-AND (soft-min): plaintiff must prove EVERY element, so the
    //     weakest established element caps the score.
    //   • Defense/dismissal outcome → noisy-OR of element FAILURES: the defense prevails if ANY element
    //     fails, so the strongest failure drives it (= 1 − plaintiff-conjunction).
    //   • Settlement/ADR outcome    → tension function: peaks when elements are genuinely MIXED (near the
    //     burden threshold) and collapses when the merits are decisive either way.
    // The three archetypes are mathematically complementary over the SAME element vector, so opposing
    // dispositions can never score identically. Element probabilities feed only the DISPOSITION score
    // (the "what would a tribunal decide" axis); evidence attestation feeds confidence/readiness
    // separately, so a strong defense score can still be UNVERIFIED when the proof is thin.
    private enum DispositionArchetype{PlaintiffMerits,DefenseMerits,Settlement,Neutral}
    private DispositionArchetype ClassifyDispositionArchetype(string name)
    {
        if(string.IsNullOrWhiteSpace(name))return DispositionArchetype.Neutral;
        // DB is the source of truth (migration 0450): if this disposition matches a canonical outcome
        // whose row declares an ArchetypeCode, honor it. Keyword classification below is only a fail-soft
        // fallback for dispositions with no configured archetype (free-text LLM outcomes, legacy rows).
        if(_canonicalOutcomeCandidates is{Count:>0})
        {
            var match=_canonicalOutcomeCandidates.FirstOrDefault(outcome=>
                string.Equals(outcome.Name,name,StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrWhiteSpace(outcome.ArchetypeCode));
            if(match is not null&&TryParseArchetypeCode(match.ArchetypeCode,out var dbArchetype))
                return dbArchetype;
        }
        var n=name.ToLowerInvariant();
        if(n.Contains("settl")||n.Contains("negotiat")||n.Contains("mediat")||n.Contains("arbitrat")||n.Contains("adr")||n.Contains("compromise")||n.Contains("consent"))
            return DispositionArchetype.Settlement;
        if(n.Contains("dismiss")||n.Contains("defense")||n.Contains("defendant")||n.Contains("deny")||n.Contains("denied")||n.Contains("no liability")||n.Contains("in favor of the movant")||n.Contains("for the movant")||n.Contains("defense-favorable")||n.Contains("summary judgment for the movant"))
            return DispositionArchetype.DefenseMerits;
        if(n.Contains("plaintiff")||n.Contains("claimant")||n.Contains("liability")||n.Contains("verdict")||n.Contains("award")||n.Contains("recover")||n.Contains("judgment for the plaintiff")||n.Contains("in favor of the plaintiff")||n.Contains("grant"))
            return DispositionArchetype.PlaintiffMerits;
        return DispositionArchetype.Neutral;
    }

    private static bool TryParseArchetypeCode(string? code,out DispositionArchetype archetype)
    {
        switch(code?.Trim().ToUpperInvariant())
        {
            case "PLAINTIFF_MERITS":archetype=DispositionArchetype.PlaintiffMerits;return true;
            case "DEFENSE_MERITS":archetype=DispositionArchetype.DefenseMerits;return true;
            case "SETTLEMENT":archetype=DispositionArchetype.Settlement;return true;
            case "NEUTRAL":archetype=DispositionArchetype.Neutral;return true;
            default:archetype=DispositionArchetype.Neutral;return false;
        }
    }

    // Maps a candidate display name back to its DB-backed canonical OutcomeCode (migration 0451) by matching
    // against the resolved outcome-candidate set. Null when the candidate is not a canonical outcome (e.g. a
    // free-text/emergent disposition) so directional scoring stays fail-soft. Case-insensitive name match.
    private string? ResolveOutcomeCodeForCandidate(string? name)
    {
        if(string.IsNullOrWhiteSpace(name)||_canonicalOutcomeCandidates.Count==0)return null;
        var match=_canonicalOutcomeCandidates.FirstOrDefault(outcome=>
            string.Equals(outcome.Name,name,StringComparison.OrdinalIgnoreCase));
        return match?.OutcomeCode;
    }

    // Maps a candidate display name back to its DB-backed DecisionContractCode (migration 0451) so the
    // landscape narrative and relative-support denominators are scoped to the independent decision contract
    // the candidate competes within. Null when the candidate is not a canonical outcome or the pack declares
    // no contract (legacy C1-C9); such candidates fall into a single default competition group. Fail-soft.
    private string? ResolveContractCodeForCandidate(string? name)
    {
        if(string.IsNullOrWhiteSpace(name)||_canonicalOutcomeCandidates.Count==0)return null;
        var match=_canonicalOutcomeCandidates.FirstOrDefault(outcome=>
            string.Equals(outcome.Name,name,StringComparison.OrdinalIgnoreCase));
        if(!string.IsNullOrWhiteSpace(match?.DecisionContractCode))return match!.DecisionContractCode;
        // Fail-soft contract inference for emergent/free-text dispositions that are NOT a verbatim canonical
        // name (e.g. the LLM says "summary judgment for the movant" rather than the seeded "Granted in part").
        // Exact-name matching alone leaves these ungrouped so the per-contract Overview cannot separate the
        // procedural landscape from the matter-resolution landscape. Infer the contract from the disposition
        // phrase using the SAME contract codes already present on the resolved pack rows (DB is the source of
        // truth for which codes exist); return null when the pack declares no contracts (legacy C1-C9).
        var contractCodes=_canonicalOutcomeCandidates
            .Select(o=>o.DecisionContractCode)
            .Where(c=>!string.IsNullOrWhiteSpace(c))
            .Select(c=>c!.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(contractCodes.Count==0)return null;
        var n=name.ToLowerInvariant();
        // Procedural disposition of a pending motion (what happens to the motion itself).
        var procedural=n.Contains("summary judgment")||n.Contains("motion")||n.Contains("granted")
            ||n.Contains("denied")||n.Contains("in part")||n.Contains("for the movant")
            ||n.Contains("for the moving party")||n.Contains("dismiss");
        // Resolution of the underlying matter (how the case concludes).
        var resolution=n.Contains("settl")||n.Contains("negotiat")||n.Contains("mediat")
            ||n.Contains("arbitrat")||n.Contains("verdict")||n.Contains("trial")
            ||n.Contains("judgment for the plaintiff")||n.Contains("judgment for the defendant")
            ||n.Contains("withdraw")||n.Contains("voluntary dismissal")||n.Contains("award");
        if(procedural&&!resolution&&contractCodes.Contains("PROCEDURAL_DISPOSITION"))return "PROCEDURAL_DISPOSITION";
        if(resolution&&!procedural&&contractCodes.Contains("MATTER_RESOLUTION"))return "MATTER_RESOLUTION";
        return null;
    }

    // Essential-evidence readiness gate (migration 0451): resolves the decision-readiness of a candidate by
    // comparing the ESSENTIAL evidence requirements configured for its outcome (table
    // Legal_DecisionDomainPackOutcomeCandidateEvidenceRequirement) against the evidence actually present in
    // the matter. Presence reuses the same deterministic signals the scope layer uses: a direct document
    // classification whose EvidenceTypeCode matches (_matterDocumentEvidenceTypeCodes), or the DB-backed
    // evidence-type name/description matching the matter presence corpus (DomainPackEvidencePresenceMatcher).
    //
    // MinVerificationProfileCode enforcement (migration 0451 §4): when a requirement names a minimum
    // verification profile, mere PRESENCE is NOT enough — the outcome cannot be decision-ready on an
    // unverified document. Such a requirement is satisfied only when the evidence type ALSO carries at least
    // one VERIFIED source assertion (_verifiedAssertionCountsByEvidenceType, built at ingest from
    // LegalSourceAssertionStates.Verified rows anchored to a classified evidence item). A present-but-unverified
    // requirement is reported as missing with a "(unverified)" qualifier so the gap is actionable. Requirements
    // with a null MinVerificationProfileCode keep the looser presence-only semantics.
    //
    // Returns required/satisfied counts and the human labels of unmet gating requirements. This is advisory:
    // it NEVER changes the composite score — it only discloses that a high-scoring outcome is not yet
    // decision-ready. Candidates with no configured essential requirements (legacy C1-C9) are always ready.
    private (int Required,int Satisfied,IReadOnlyList<string> Missing) ResolveEssentialEvidenceReadiness(string? name)
    {
        var outcomeCode=ResolveOutcomeCodeForCandidate(name);
        if(outcomeCode is null||_outcomeCandidateEvidenceRequirements.Count==0)
            return (0,0,[]);
        var essentials=_outcomeCandidateEvidenceRequirements
            .Where(req=>req.IsEssential&&string.Equals(req.OutcomeCode,outcomeCode,StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if(essentials.Length==0)
            return (0,0,[]);
        var evidenceByCode=_packEvidenceTypes.ToDictionary(e=>e.EvidenceTypeCode,StringComparer.OrdinalIgnoreCase);
        var presenceTokens=_matterPresenceTokens as IReadOnlySet<string>??_matterPresenceTokens.ToHashSet(StringComparer.Ordinal);
        var missing=new List<string>();
        var satisfied=0;
        foreach(var requirement in essentials)
        {
            var present=_matterDocumentEvidenceTypeCodes.Contains(requirement.EvidenceTypeCode)
                ||(evidenceByCode.TryGetValue(requirement.EvidenceTypeCode,out var evidenceType)
                    &&DomainPackEvidencePresenceMatcher.IsPresent(evidenceType,presenceTokens,_matterDocumentEvidenceTypeCodes));
            var requiresVerification=!string.IsNullOrWhiteSpace(requirement.MinVerificationProfileCode);
            var verified=!requiresVerification
                ||_verifiedAssertionCountsByEvidenceType.GetValueOrDefault(requirement.EvidenceTypeCode)>0;
            if(present&&verified)
            {
                satisfied++;
                continue;
            }
            var label=evidenceByCode.TryGetValue(requirement.EvidenceTypeCode,out var evidenceLabel)&&!string.IsNullOrWhiteSpace(evidenceLabel.Name)
                ?evidenceLabel.Name
                :requirement.EvidenceTypeCode;
            // Present but unverified: disclose the stronger (verification) gap rather than implying the
            // document is absent, so the user knows to verify rather than re-upload.
            missing.Add(present&&!verified?$"{label} (unverified)":label);
        }
        return (essentials.Length,satisfied,missing);
    }

    // Extracts the DimensionCode from a deterministic Domain Pack Level-1 branch code (format "DIM_{code}",
    // migration 0407 convention). Returns null for non-dimension branches so only L1 element axes feed the
    // signed directional adjustment. Case-insensitive prefix match.
    private static string? ExtractDimensionCode(string? branchCode)
    {
        if(string.IsNullOrWhiteSpace(branchCode))return null;
        const string prefix="DIM_";
        return branchCode.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&branchCode.Length>prefix.Length
            ?branchCode[prefix.Length..]
            :null;
    }

    // Resolves the DB-backed DimensionCode for ANY scored branch, not only the L1 DIM_ element axes. The
    // branches that actually feed the disposition element vector are the L2 Domain Pack children: CPT_{concept}
    // and EVD_{evidenceType} (BuildDomainPackLevel2Branches). Their parent dimension identity is NOT in the
    // branch code - it is recorded deterministically in the per-run scope ledger (RecordScope persists each
    // child's dimensionCode keyed by NormalizeCode(branchCode)). Before this resolver the directional-adjustment
    // loop called ExtractDimensionCode alone, which only matches "DIM_" prefixes, so every CPT_/EVD_ branch
    // returned null, the signed directional vectors never accumulated, and legally opposite same-archetype
    // outcomes collapsed to an identical gated composite (the observed identical-support tie). This maps each
    // scored branch back to its canonical DimensionCode using the authoritative scope ledger first, then falls
    // back to the DIM_ prefix. No display-name/keyword inference: the mapping is the DB-seeded pack identity.
    private string? ResolveScoredBranchDimensionCode(WideBranchRecord branch)
    {
        if(branch.BranchCode is{Length:>0}branchCode)
        {
            if(_scopeLedgerByBranchCode.TryGetValue(NormalizeCode(branchCode),out var scopeIndex)
                &&scopeIndex>=0&&scopeIndex<_scopeLedger.Count)
            {
                var ledgerDimension=_scopeLedger[scopeIndex].DimensionCode;
                if(!string.IsNullOrWhiteSpace(ledgerDimension))return ledgerDimension;
            }
            var direct=ExtractDimensionCode(branchCode);
            if(direct is not null)return direct;
        }
        return null;
    }

    // Signed directional contribution (migration 0451). Maps a dimension's strength onto a specific outcome
    // using the DB-backed DirectionCode/Weight so mirror outcomes (e.g. M3 Plaintiff vs M4 Defense) move in
    // OPPOSITE directions on a shared element axis instead of both absorbing the same positive evidence:
    //   SUPPORTS => + (dimensionStrength-0.5)*2*Weight   (above-threshold strength lifts the outcome)
    //   OPPOSES  => - (dimensionStrength-0.5)*2*Weight   (above-threshold strength suppresses the outcome)
    //   NEUTRAL/UNKNOWN or no mapping => 0 (never treated as negative evidence)
    // dimensionStrength is a 0..1 satisfaction probability. Fail-soft: returns 0 when nothing is configured.
    private decimal ResolveDirectionalContribution(string? outcomeCode,string? dimensionCode,decimal dimensionStrength)
    {
        if(string.IsNullOrWhiteSpace(outcomeCode)||string.IsNullOrWhiteSpace(dimensionCode)||_outcomeCandidateDimensions.Count==0)
            return 0m;
        var mapping=_outcomeCandidateDimensions.FirstOrDefault(m=>
            string.Equals(m.OutcomeCode,outcomeCode,StringComparison.OrdinalIgnoreCase)&&
            string.Equals(m.DimensionCode,dimensionCode,StringComparison.OrdinalIgnoreCase));
        if(mapping is null)return 0m;
        var signedStrength=(dimensionStrength-0.5m)*2m*mapping.Weight;
        return mapping.DirectionCode?.Trim().ToUpperInvariant() switch
        {
            "SUPPORTS"=>signedStrength,
            "OPPOSES"=>-signedStrength,
            _=>0m, // NEUTRAL / UNKNOWN: explicitly no polarity; absence is a gap, not negative evidence
        };
    }

    // Essential-element readiness (migration 0451). An outcome is decision-ready only when every dimension it
    // flags IsEssentialElement is satisfied to the threshold AND every essential evidence requirement is
    // covered. Returns the set of unmet essential items so the narrative can disclose readiness GAPS without
    // ever treating a missing item as negative evidence. Fail-soft: no configuration => ready with no gaps.
    private IReadOnlyList<string> ResolveEssentialReadinessGaps(
        string? outcomeCode,
        IReadOnlyDictionary<string,decimal> dimensionStrengths,
        IReadOnlySet<string> coveredEvidenceTypeCodes,
        decimal satisfactionThreshold=0.5m)
    {
        if(string.IsNullOrWhiteSpace(outcomeCode))return [];
        var gaps=new List<string>();
        foreach(var mapping in _outcomeCandidateDimensions.Where(m=>
            m.IsEssentialElement&&string.Equals(m.OutcomeCode,outcomeCode,StringComparison.OrdinalIgnoreCase)))
        {
            if(!dimensionStrengths.TryGetValue(mapping.DimensionCode,out var strength)||strength<satisfactionThreshold)
                gaps.Add($"element:{mapping.DimensionCode}");
        }
        foreach(var requirement in _outcomeCandidateEvidenceRequirements.Where(r=>
            r.IsEssential&&string.Equals(r.OutcomeCode,outcomeCode,StringComparison.OrdinalIgnoreCase)))
        {
            if(!coveredEvidenceTypeCodes.Contains(requirement.EvidenceTypeCode))
                gaps.Add($"evidence:{requirement.EvidenceTypeCode}");
        }
        return gaps;
    }

    // Computes the gated disposition composite from the per-branch effective element-satisfaction scores.
    // Element axis = the TOP level present in the branch set (the legal elements); deeper sub-issue
    // branches already rolled up into their element's effective score upstream, so gating on the element
    // layer avoids product underflow across hundreds of branches while preserving the "weakest element is
    // dispositive" semantics. Soft gates (0.7·extreme + 0.3·mean) keep a single noisy element from making
    // the whole outcome brittle while still letting a clearly-failed element dominate.
    private static (decimal Composite,string Archetype,string Rationale) ComputeGatedDispositionComposite(
        DispositionArchetype archetype,
        IReadOnlyList<(WideBranchRecord Branch,decimal Score)> scored,
        IReadOnlyDictionary<Guid,decimal> rfnBranchWeights)
    {
        if(scored.Count==0)return(0m,archetype.ToString(),"no element axes");
        var topLevel=scored.Min(s=>s.Branch.LevelNumber);
        var elementScores=scored.Where(s=>s.Branch.LevelNumber==topLevel).ToArray();
        // A missing admitted source does not prove that an element failed. Preserve the scored
        // candidate×branch cells elsewhere, but treat an ungrounded element as unknown here.
        var elements=elementScores
            .Select(s=>s.Branch.EvidenceCount>0?s.Score:0.5m).ToArray();
        var minP=elements.Min();
        var maxP=elements.Max();
        var meanP=elements.Average();
        decimal composite;
        string rationale;
        switch(archetype)
        {
            case DispositionArchetype.PlaintiffMerits:
                composite=.7m*minP+.3m*meanP;
                rationale=$"conjunctive (all {elements.Length} elements required); weakest element {minP:0.00}";
                break;
            case DispositionArchetype.DefenseMerits:
                var plaintiffConjunction=.7m*minP+.3m*meanP;
                composite=1m-plaintiffConjunction;
                rationale=$"disjunctive over element failures; strongest failure {(1m-minP):0.00}";
                break;
            case DispositionArchetype.Settlement:
                var spread=elements.Select(p=>Math.Abs(p-.5m)).Average();
                var observedFraction=(decimal)elementScores.Count(s=>s.Branch.EvidenceCount>0)/elements.Length;
                composite=.5m+(Math.Clamp(1m-2m*spread,0m,1m)-.5m)*observedFraction;
                rationale=$"tension/uncertainty; mean distance from preponderance {spread:0.00}";
                break;
            default:
                var membership=scored.Sum(s=>rfnBranchWeights.TryGetValue(s.Branch.WideBranchId,out var w)&&w>0m?w:0m);
                composite=membership>0m
                    ?scored.Sum(s=>(rfnBranchWeights.TryGetValue(s.Branch.WideBranchId,out var w)&&w>0m?w:0m)*(s.Branch.EvidenceCount>0?s.Score:.5m))/membership
                    :meanP;
                rationale="neutral membership-weighted average (unclassified archetype)";
                break;
        }
        return(Math.Clamp(composite,0m,1m),archetype.ToString(),rationale);
    }

    // Shared disposition scoring: applies the legal-archetype element gate AND the DB-backed signed
    // directional adjustment (migration 0451) to a candidate's per-branch element scores, returning a
    // differentiated composite in [0,1] plus a human rationale. This is the SAME logic the matrix-omission
    // recovery path uses; it is extracted here so the PRIMARY matrix path can apply it too. Without this,
    // the primary path scored every disposition with a flat membership-weighted mean over the shared element
    // vector, so on a low/zero-evidence legal EVALUATE run legally opposite outcomes (grant vs. deny vs.
    // defense vs. settlement) collapsed to an identical composite (the observed 0.554 tie). The gate scores
    // opposing archetypes complementarily (plaintiff conjunctive, defense disjunctive-over-failures,
    // settlement tension) and the directional vectors move mirror outcomes in OPPOSITE directions on each
    // shared axis, so distinct legal requirements produce distinct scores. Fail-soft: when the candidate is
    // not a classifiable disposition the caller keeps its original composite (returns null).
    private (decimal Composite,string Rationale)? TryComputeDispositionComposite(
        string name,
        IReadOnlyList<(WideBranchRecord Branch,decimal Score)> scored,
        IReadOnlyDictionary<Guid,decimal> rfnBranchWeights)
    {
        if(!IsLegalDecisionEvaluationRun||!IsDecisionOutcomeCandidate(name)||scored.Count==0)return null;
        var archetype=ClassifyDispositionArchetype(name);
        if(archetype==DispositionArchetype.Neutral)return null;
        var(gatedComposite,_,gateRationale)=ComputeGatedDispositionComposite(archetype,scored,rfnBranchWeights);
        var outcomeCode=ResolveOutcomeCodeForCandidate(name);
        var composite=gatedComposite;
        var rationale=gateRationale;
        if(outcomeCode is not null&&_outcomeCandidateDimensions.Count>0)
        {
            decimal directionAccum=0m,directionWeight=0m;
            var topLevel=scored.Min(s=>s.Branch.LevelNumber);
            var mappedAxes=0;
            foreach(var item in scored.Where(s=>s.Branch.LevelNumber==topLevel))
            {
                var dimensionCode=ResolveScoredBranchDimensionCode(item.Branch);
                if(dimensionCode is null||item.Branch.EvidenceCount<=0)continue;
                var mapping=_outcomeCandidateDimensions.FirstOrDefault(m=>
                    string.Equals(m.OutcomeCode,outcomeCode,StringComparison.OrdinalIgnoreCase)&&
                    string.Equals(m.DimensionCode,dimensionCode,StringComparison.OrdinalIgnoreCase));
                if(mapping is null||mapping.Weight<=0m||mapping.DirectionCode?.Trim().ToUpperInvariant() is not ("SUPPORTS" or "OPPOSES"))continue;
                var contribution=ResolveDirectionalContribution(outcomeCode,dimensionCode,item.Score);
                directionAccum+=contribution;
                directionWeight+=mapping.Weight;
                mappedAxes++;
            }
            if(directionWeight>0m)
            {
                var directionMean=directionAccum/directionWeight; // signed, roughly [-1,1]
                composite=Math.Clamp(gatedComposite+directionMean*0.15m,0m,1m);
                rationale=$"{gateRationale}; directional \u0394 {directionMean:+0.00;-0.00} over {directionWeight:0} mapped axes";
            }
        }
        return(Math.Clamp(composite,0m,1m),rationale);
    }

    // R2 candidate/branch separation: on a legal EVALUATE run a hierarchy branch whose head IS a
    // disposition ("Grant summary judgment", "Deny the motion") is a GLOBAL OUTCOME CANDIDATE, not a
    // shared-dependency scoring criterion.
    // it and keeps it out of the candidate pool. Demote such branches to NonScoring so the shared
    // dependency forest keeps only the procedural/legal/factual/burden/evidentiary sub-issues while the
    // dispositions compete as candidates. No-op outside a legal EVALUATE run.
    private bool IsDispositionBranch(WideBranchRecord branch)
    {
        if(!IsLegalDecisionEvaluationRun)return false;
        if(string.IsNullOrWhiteSpace(branch.DisplayName))return false;
        return IsDecisionOutcomeCandidate(branch.DisplayName);
    }

    // R3 branch-echo scope fix: the V3.4.6 branch-echo rejection discards any candidate whose canonical
    // identity equals a hierarchy branch name (a dimension label leaking into the pool). On a legal
    // EVALUATE run the competing DISPOSITIONS are themselves survivor branches (demoted to NonScoring by
    // IsDispositionBranch, never eliminated), so treating them as branch echoes silently removes EVERY
    // disposition from the scored pool and the Candidate x Branch competition never executes. Build the
    // echo-key set from ONLY the true scoring dimensions: disposition survivor branches are excluded so a
    // genuine competing outcome is never mistaken for a dimension label. No-op outside a legal EVALUATE
    // run (no branch is a disposition), so non-legal entity ranking keeps the full branch-echo guard.
    private HashSet<string> BuildBranchEchoKeys(IReadOnlyCollection<WideBranchRecord> survivors)
        =>survivors
            .Where(branch=>!IsDispositionBranch(branch))
            .Select(branch=>CandidateIdentityKey(branch.DisplayName))
            .Where(key=>key.Length>0)
            .ToHashSet(StringComparer.Ordinal);

    // R3 EVALUATE candidate generation hint: on a legal EVALUATE run the candidate enumeration stage must
    // produce GENUINELY COMPETING outcome candidates (mutually-exclusive dispositions the court could
    // reach), not the compatible decision dependencies the hierarchy surfaces. The supplied Current
    // Outcome must appear as ONE candidate among real alternatives, never the sole/foregone answer. No
    // hint on IMPLEMENT_DRAFT (the disposition is already specified) or when there is no matter context.
    private string BuildCandidateEnumerationDecisionHint()
    {
        if(_matterContext is null||_decisionIntent.CurrentOutcomeIsHardConstraint)return string.Empty;
        var suppliedOutcome=FindMatterFieldValue("Current Outcome");
        var requestedDisposition=FindMatterFieldValue("Requested Disposition");
        var sb=new StringBuilder();
        sb.Append("\nDECISION-EVALUATION CANDIDATE RULE: enumerate genuinely COMPETING, mutually-exclusive outcome candidates the tribunal could reach for this matter (e.g. grant in full, grant in part, deny, remand, dismiss, settle). Do NOT emit compatible decision dependencies or sub-issues as candidates.");
        // R2 candidate normalization: merge dispositions that are the same outcome under different wording,
        // keep genuinely different grounds for denial as distinct candidates (they lead to different
        // dependency gates), and reject an outcome that would require a separate procedural vehicle the
        // moving party never requested (e.g. judgment for the non-movant when only the movant's motion is
        // before the court) unless that vehicle is explicitly within this matter's requested relief.
        sb.Append(" NORMALIZE the candidate pool: (a) collapse duplicate or conditionally-equivalent dispositions into ONE candidate; (b) keep materially DIFFERENT grounds for denial as separate candidates when they turn on different requirements; (c) DO NOT propose a disposition that requires an independent, unrequested procedural vehicle (for example judgment for the party who did not move) unless that vehicle is expressly part of the requested relief.");
        if(!string.IsNullOrWhiteSpace(requestedDisposition))
            sb.Append(" The user's requested disposition is an OBJECTIVE to test, not a given: '").Append(requestedDisposition).Append("'.");
        if(!string.IsNullOrWhiteSpace(suppliedOutcome))
            sb.Append(" Include the supplied current outcome as exactly ONE competing candidate, not the default answer: '").Append(suppliedOutcome).Append("'.");
        return sb.ToString();
    }

    // A hard constraint "restates" a supplied decision when it shares a substantial normalized token
    // overlap with the supplied CurrentOutcome or RequestedDisposition. Deterministic and zero-LLM.
    private static bool RestatesSuppliedDecision(string constraint,string? suppliedOutcome,string? requestedDisposition)
    {
        var constraintTokens=DecisionOverlapTokens(constraint);
        if(constraintTokens.Count==0)return false;
        return HasMajorityOverlap(constraintTokens,DecisionOverlapTokens(suppliedOutcome))
            ||HasMajorityOverlap(constraintTokens,DecisionOverlapTokens(requestedDisposition));
    }

    private static bool HasMajorityOverlap(HashSet<string> constraintTokens,HashSet<string> sourceTokens)
    {
        if(sourceTokens.Count==0)return false;
        var shared=constraintTokens.Count(sourceTokens.Contains);
        // Demote only when the constraint is largely a restatement of the supplied value: at least half of
        // its meaningful tokens are present in the supplied outcome/disposition.
        return shared>0&&shared>=Math.Max(2,(int)Math.Ceiling(constraintTokens.Count/2.0));
    }

    private static readonly HashSet<string> DecisionStopWords=new(StringComparer.OrdinalIgnoreCase)
    {
        "the","a","an","and","or","of","to","for","in","on","with","is","are","be","that","this",
        "grant","relief","reserve","issue","issues","unresolved","fixed","disposition","order",
    };

    private static HashSet<string> DecisionOverlapTokens(string? text)
    {
        var tokens=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(string.IsNullOrWhiteSpace(text))return tokens;
        foreach(var raw in text.Split([' ','\t','\n','\r','-','—',',',';','.','/','(',')'],StringSplitOptions.RemoveEmptyEntries))
        {
            var token=raw.Trim();
            if(token.Length<3||DecisionStopWords.Contains(token))continue;
            tokens.Add(token);
        }
        return tokens;
    }

    // R2 DEV diagnostic surface: exposes the exact serialized Matter context projected into the proposal
    // prompts plus the applied Domain Pack, so DEV can verify field identity/provenance end-to-end. Null
    // when no matter context was loaded for this run.
    private WideMatterContextDiagnosticDto? BuildMatterContextDiagnostic()
        => _matterContext is null
            ? null
            : new WideMatterContextDiagnosticDto(
                _matterContext.MatterId,
                _matterContext.DomainPackCode,
                _matterContext.PracticeAreaCode,
                _matterContext.ToPromptBlock(),
                !string.IsNullOrEmpty(_matterContextBlock))
            {
                ResolvedDomainPackId=_resolvedDomainPackId,
                ResolvedDomainPackCode=_resolvedDomainPackCode,
                DecisionIntent=_decisionIntent.Intent.ToString(),
                DecisionIntentReason=_decisionIntent.Reason,
                CurrentOutcomeIsHardConstraint=_decisionIntent.CurrentOutcomeIsHardConstraint,
                CandidateCompetitionStatus=_candidateCompetitionStatus,
                OutcomeNodeCount=_legalNormalization?.OutcomeNodeCount??0,
                ProposedCandidateCount=_legalNormalization?.ProposedCandidateCount??0,
                SemanticProposalStatus=_legalNormalization is null?null:"PROJECTED",
                NormalizationGateStatus=_normalizationGateStatus,
                NormalizedCandidateCount=_legalNormalization?.GateResult.Diagnostics.NormalizedCandidates??0,
                MergeCount=DecisionCount(_legalNormalization,"Merge"),
                KeepDistinctCount=DecisionCount(_legalNormalization,"KeepDistinct"),
                RequiresReviewCount=DecisionCount(_legalNormalization,"RequiresReview"),
                SharedDependencyCount=_legalNormalization?.GateResult.Diagnostics.SharedDependencies??0,
                CandidateDependencyRelationCount=_legalNormalization?.GateResult.Diagnostics.ValidatedRelationCount??0,
                RegistrationPlanStatus=_legalNormalization is null?null:(_legalNormalization.Plan.IsValid?"VALID":"INVALID"),
                RegisteredCandidateIds=_legalNormalization?.Plan.EligibleCandidateSemanticIds.ToArray()??[],
                CompetitionEligibility=_normalizationGateStatus is null?null:(_legalNormalization?.EligibleCandidateNames.Count>0?"ELIGIBLE":"NONE"),
                ScoredCandidateIds=_scoredCandidateIds.ToArray(),
                DecisionReadinessStatus=_decisionReadinessStatus
            };

    // R4 diagnostic helper: reads a normalization-decision bucket (Merge / KeepDistinct / RequiresReview)
    // from the gate's DecisionCounts map, returning 0 when the gate did not run or the bucket is absent.
    private static int DecisionCount(LegalNormalizationOutcome? outcome,string decisionKey)
        => outcome is not null&&outcome.GateResult.Diagnostics.DecisionCounts.TryGetValue(decisionKey,out var count)?count:0;

    // Cache-first live external grounding for interpretive narrowing paths. Any failure returns an
    // empty collection so the Wide pipeline never breaks when the provider is unavailable.
    // Retrievals run concurrently under a bounded gate; results merge in branch-priority order.
    private async Task<IReadOnlyCollection<WideExternalKnowledgeSnippet>> GatherExternalKnowledgeAsync(WideSearchRequest request,Guid executionId,IReadOnlyCollection<WideBranchRecord> interpretiveBranches,int retrievalConcurrency,IReadOnlyList<LegalAuthorityReference> proposedLegalAuthorities,int groundingBudgetSeconds,CancellationToken cancellationToken)
    {
        if(interpretiveBranches.Count==0)return [];
        // Total wall-clock budget for the WHOLE grounding phase (all branches x all sources).
        // Per-call source timeouts still apply, but many slow-but-not-failing calls can otherwise
        // stack into a multi-minute stall between LLM stages. When the budget elapses, in-flight
        // retrievals are cancelled fail-soft and the run proceeds with the evidence already gathered.
        // Grounding is advisory, so a truncated phase never fails the search. 0 disables the budget.
        var outerToken=cancellationToken;
        using var budgetCts=CancellationTokenSource.CreateLinkedTokenSource(outerToken);
        if(groundingBudgetSeconds>0)budgetCts.CancelAfter(TimeSpan.FromSeconds(groundingBudgetSeconds));
        cancellationToken=budgetCts.Token;
        var phaseStopwatch=System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var isLegalContext=string.Equals(request.ContextCode?.Trim(),WideSearchContexts.Legal,StringComparison.OrdinalIgnoreCase);
            // Matter governing-law sovereign for the deterministic evidence-scope gate. The AUTHORITATIVE
            // source is the saved matter legal-scope (Governing Law → Jurisdiction → State); the free-text
            // question is only a fallback. A matter can target New York (e.g. the Sapini MVA matter, whose
            // venue is "New York - Supreme Court, Westchester County") even though the user's question never
            // literally says "New York". If the sovereign were read from request.Query alone it would be
            // null for such matters, the scope gate below would silently become a no-op, and out-of-state
            // authorities (e.g. California Code of Civil Procedure) would be admitted as support. When the
            // matter targets a specific US-state sovereign, a retrieved source that positively identifies a
            // DIFFERENT state sovereign is out of scope and is denied promotion in ClassifyLegalSnippet.
            var targetSovereign=ResolveMatterTargetSovereign(request.Query);
            // Resolve the active grounding source for the request's context. LEGAL routes through the
            // legal sources (CourtListener case law + GovInfo/eCFR + DB-backed concept resolution);
            // every other context prefers the general web knowledge provider. Both paths share caching,
            // budgeting, and dedup behavior.
            //
            // DB stays the source of truth for the default context (GENERAL); we do NOT force LEGAL as
            // the default. Instead, this is a legal-research product, so when a non-LEGAL query cannot
            // actually ground (the general web provider is disabled or has no API key) but legal grounding
            // IS available, we fall back to the legal path rather than returning zero evidence. A query
            // explicitly run under LEGAL always uses the legal path.
            int maximumQueries,maximumSnippets,cacheHours;
            // Concept -> authority map (DB-backed) used only in the legal path when a branch names no
            // explicit citation, so concept-only doctrines can still resolve to verifiable citations.
            IReadOnlyCollection<WideLegalConceptAuthorityDto> legalConceptMap=[];
            // Retrieval delegate takes the authority kind so the legal path can route a specific
            // authority to the correct source; the web path ignores it.
            Func<string,LegalAuthorityKind,CancellationToken,Task<IReadOnlyCollection<WideExternalKnowledgeSnippet>>> retrieve;
            // Effective flag: whether this execution grounds through the legal sources. Starts from the
            // explicit context and may be promoted below when the web provider is unusable.
            var useLegalGrounding=isLegalContext;
            if(!isLegalContext)
            {
                // Non-LEGAL context: try the general web provider first. If it is disabled or missing an
                // API key, fall back to legal grounding (when enabled) instead of returning nothing.
                var configuration=await wideRepository.GetExternalGroundingConfigurationAsync(request.TenantId,cancellationToken);
                if(configuration.Enabled&&!string.IsNullOrWhiteSpace(configuration.ApiKey))
                {
                    maximumQueries=configuration.MaximumQueriesPerExecution;
                    maximumSnippets=configuration.MaximumSnippetsPerQuery;
                    cacheHours=configuration.CacheHours;
                    retrieve=(query,_,token)=>externalKnowledgeProvider.SearchAsync(query,configuration,token);
                    goto sourceResolved;
                }
                // Web provider unusable: attempt legal fallback so the run still produces grounded evidence.
                var legalFallback=await wideRepository.GetLegalGroundingConfigurationAsync(request.TenantId,cancellationToken);
                if(!legalFallback.Enabled)
                {
                    logger.LogWarning("LEGAL-TRACE stage=0-router outcome=NO_SOURCE contextCode={ContextCode}; general web provider unusable (enabled={WebEnabled}, apiKeyPresent={ApiKeyPresent}) and legal grounding disabled. Zero grounding evidence will be admitted.",request.ContextCode,configuration.Enabled,!string.IsNullOrWhiteSpace(configuration.ApiKey));
                    return [];
                }
                logger.LogInformation("LEGAL-TRACE stage=0-router outcome=FALLBACK_LEGAL contextCode={ContextCode}; general web provider unusable (enabled={WebEnabled}, apiKeyPresent={ApiKeyPresent}), routing through legal grounding sources instead.",request.ContextCode,configuration.Enabled,!string.IsNullOrWhiteSpace(configuration.ApiKey));
                useLegalGrounding=true;
            }
            {
                var legalConfiguration=await wideRepository.GetLegalGroundingConfigurationAsync(request.TenantId,cancellationToken);
                if(!legalConfiguration.Enabled)return [];
                maximumQueries=legalConfiguration.MaximumQueriesPerExecution;
                maximumSnippets=legalConfiguration.MaximumSnippetsPerQuery;
                cacheHours=legalConfiguration.CacheHours;
                retrieve=(query,kind,token)=>legalRetriever.SearchAsync(query,legalConfiguration,kind,token);
                legalConceptMap=await wideRepository.GetLegalConceptAuthoritiesAsync(request.TenantId,cancellationToken);
                // Loud, explicit signal when the DB-backed concept->authority map is empty in a legal
                // grounding run: concept-only doctrines (cure, waiver, perfect tender, ...) then resolve
                // to NO citation, the citation-driven retrievers never fire, and grounding silently
                // returns zero evidence. An empty map almost always means migration 0184 has not been
                // applied to this database, so surface it as a warning instead of failing quietly.
                if(legalConceptMap.Count==0)
                    logger.LogWarning("LEGAL-TRACE stage=0-conceptmap outcome=EMPTY tenantId={TenantId}; POLOXI.Legal_LegalConceptAuthority returned 0 rows. Concept-only legal questions cannot resolve to a citation and will admit zero grounding evidence. Verify migration 0184_IntelligenceWideLegalConceptAuthority.sql has been applied to this database.",request.TenantId);
            }
            sourceResolved:
            var notBeforeUtc=DateTime.UtcNow.AddHours(-cacheHours);
            var targets=interpretiveBranches.OrderBy(item=>item.LevelNumber).ThenByDescending(item=>item.Confidence).Take(maximumQueries).ToArray();
            var results=new IReadOnlyCollection<WideExternalKnowledgeSnippet>[targets.Length];
            using var retrievalGate=new SemaphoreSlim(Math.Max(1,retrievalConcurrency));
            // A specific authority is searched with a CLEAN provider query (the authority name only) so
            // relevance is not diluted, then the retrieved snippets are stamped with explicit branch
            // attribution (BranchId/BranchDisplayName) so ComputeEvidenceSupport links them to the branch
            // deterministically. The attribution query (containing the branch display name) is retained
            // for the cache key and legacy fallback. Verification drops snippets that do not actually
            // reference the authority. When no authority is supplied (concept fallback / web),
            // providerQuery == attributionQuery.
            async Task<IReadOnlyList<WideExternalKnowledgeSnippet>> RetrieveStampedAsync(WideBranchRecord branch,string providerQuery,string attributionQuery,LegalAuthorityKind kind,LegalAuthorityReference? verify)
            {
                var branchClaim=$"{branch.DisplayName}. {branch.Interpretation}";
                var cached=await wideRepository.GetCachedExternalKnowledgeAsync(request.TenantId,attributionQuery,notBeforeUtc,cancellationToken);
                if(cached.Count>0)
                {
                    // Cache may predate the scope gate (or the matter sovereign may differ), so apply the
                    // same deterministic jurisdiction eligibility to cached snippets in the legal path.
                    var cachedEligible=useLegalGrounding?FilterScopeEligible(cached,targetSovereign):cached;
                    return cachedEligible.Take(maximumSnippets).Select(snippet=>StampBranch(snippet,branch,attributionQuery)).ToArray();
                }
                var retrieved=await retrieve(providerQuery,kind,cancellationToken);
                if(retrieved.Count==0)return [];
                IReadOnlyList<WideExternalKnowledgeSnippet> stamped;
                if(verify is{}authority)
                {
                    // MANDATORY identity gate first, then scope-eligibility, then deterministic proposition-support
                    // weighting. Snippets that fail identity are UNVERIFIED and snippets that name a different
                    // US-state sovereign than the matter are SCOPE_INELIGIBLE; both are dropped so they never
                    // become evidence.
                    var classified=retrieved
                        .Select(snippet=>(snippet,classification:ClassifyLegalSnippet(snippet,authority,branchClaim,targetSovereign)))
                        .ToArray();
                    // STAGE 5-6 (identity + proposition support): show per-snippet whether identity matched
                    // and the separate support score/status, so an accurately retrieved authority that was
                    // dropped is distinguishable from one merely low on proposition support.
                    var identityMatched=classified.Count(item=>item.classification.IdentityVerified);
                    logger.LogInformation("LEGAL-TRACE stage=5-identity branchId={BranchId} authority=\"{Authority}\" retrieved={Retrieved} identityMatched={Matched} details=[{Details}]",branch.WideBranchId,authority.Query,retrieved.Count,identityMatched,string.Join(" | ",classified.Take(5).Select(item=>$"\"{Truncate(item.snippet.Title,80)}\" identity={item.classification.IdentityVerified} support={item.classification.SupportScore:F2} status={item.classification.Status}")));
                    stamped=classified
                        .Where(item=>item.classification.IdentityVerified)
                        .Take(maximumSnippets)
                        .Select(item=>StampBranch(item.snippet,branch,attributionQuery) with
                        {
                            AuthorityKind=authority.Kind.ToString(),
                            AuthorityIdentityVerified=true,
                            PropositionSupportScore=item.classification.SupportScore,
                            PropositionSupportStatus=item.classification.Status
                        })
                        .ToArray();
                    // STAGE 7 (branch attribution): confirm verified snippets carry the explicit BranchId
                    // used by ComputeEvidenceSupport (not a fragile query-substring match).
                    if(stamped.Count>0)
                        logger.LogInformation("LEGAL-TRACE stage=7-attribution branchId={BranchId} authority=\"{Authority}\" verifiedSnippets={Count} allCarryBranchId={AllCarry}",branch.WideBranchId,authority.Query,stamped.Count,stamped.All(snippet=>snippet.BranchId==branch.WideBranchId));
                }
                else
                {
                    // Concept fallback / doctrinal / general-web: no named authority to gate on, so the
                    // identity gate does not apply. In the LEGAL path these snippets still must not be
                    // admitted when they name a DIFFERENT US-state sovereign than the matter — otherwise an
                    // out-of-scope regulation (e.g. eCFR Alabama storage-tank) retrieved via a doctrinal
                    // fallback query would be promoted with no scope check. The general-web path (non-legal)
                    // keeps its neutral behavior. Verification fields stay at their neutral defaults.
                    var eligible=useLegalGrounding
                        ?retrieved.Where(snippet=>SnippetJurisdictionEligible(snippet,targetSovereign))
                        :retrieved;
                    stamped=eligible.Take(maximumSnippets).Select(snippet=>StampBranch(snippet,branch,attributionQuery)).ToArray();
                    if(useLegalGrounding&&stamped.Count<retrieved.Count)
                        logger.LogInformation("LEGAL-TRACE stage=5-scope branchId={BranchId} query=\"{Query}\" retrieved={Retrieved} scopeEligible={Eligible} targetSovereign={Target}",branch.WideBranchId,Truncate(providerQuery,80),retrieved.Count,stamped.Count,targetSovereign??"(none)");
                }
                if(stamped.Count==0)return [];
                await wideRepository.SaveExternalKnowledgeAsync(request.TenantId,request.UserId,attributionQuery,stamped,executionId,cancellationToken);
                // STAGE 8 (persistence): confirm verified snippets were persisted under the attribution key.
                logger.LogInformation("LEGAL-TRACE stage=8-persist branchId={BranchId} attributionQuery=\"{AttributionQuery}\" persisted={Count}",branch.WideBranchId,attributionQuery,stamped.Count);
                return stamped;
            }
            await Task.WhenAll(targets.Select(async(branch,index)=>
            {
                // Budget expiry while queued behind the gate is fail-soft: the branch simply yields
                // no snippets instead of faulting the whole Task.WhenAll.
                try{await retrievalGate.WaitAsync(cancellationToken);}
                catch(OperationCanceledException)when(!outerToken.IsCancellationRequested){results[index]=[];return;}
                try
                {
                    var conceptQuery=BuildCandidateSeekingQuery(request.Query,branch.DisplayName);
                    // LEGAL: search the specific authorities the branch cites, routed by type and verified.
                    // Fall back to the concept query when the branch names no recognizable authority.
                    var authorities=useLegalGrounding
                        ?ExtractLegalAuthorities($"{branch.DisplayName}. {branch.Interpretation}. {branch.SearchText}")
                        :[];
                    // LEGAL scope pre-filter: drop any EXTRACTED authority whose own citation text names a
                    // DIFFERENT US-state sovereign than the matter (e.g. the model free-associates a California
                    // statute on a New York matter). Without this, such a citation makes authorities.Count>0 and
                    // SUPPRESSES the in-state concept-map fallback below; the out-of-state source is then fetched
                    // and correctly dropped by the post-retrieval scope gate, leaving the branch with ZERO
                    // evidence. Removing it lets the in-jurisdiction concept fallback produce the right citations.
                    if(useLegalGrounding&&authorities.Count>0)
                        authorities=FilterAuthoritiesToSovereign(authorities,targetSovereign);
                    // LEGAL concept fallback: when no explicit citation was named, resolve the branch's
                    // decisive doctrine to concrete UCC/U.S. Code citations via the DB-backed concept map,
                    // so concept-only questions still produce verifiable authorities instead of a diluted
                    // web query. Resolved citations route through the same identity/support gate.
                    if(useLegalGrounding&&authorities.Count==0)
                    {
                        var resolved=ResolveConceptAuthorities($"{branch.DisplayName}. {branch.Interpretation}. {branch.SearchText}. {request.Query}",legalConceptMap,targetSovereign);
                        if(resolved.Count>0)
                        {
                            authorities=resolved;
                            logger.LogInformation("LEGAL-TRACE stage=1-concept branchId={BranchId} branch=\"{Branch}\" resolvedFromConcept={Count} authorities=[{Authorities}]",branch.WideBranchId,branch.DisplayName,resolved.Count,string.Join(" | ",resolved.Select(a=>$"{a.Query} (kind={a.Kind}, tokens=[{string.Join(",",a.VerificationTokens)}])")));
                        }
                    }
                    // V3.20: last-resort authority leads. When a legal branch names no citation AND the concept
                    // map resolved nothing, use the model-PROPOSED authorities as retrieval leads so the branch
                    // is not left ungrounded. These are UNTRUSTED: they flow through the SAME identity/support
                    // admission gate in RetrieveStampedAsync (verify: authority), so an unverifiable proposal
                    // simply yields no admitted snippet and never inflates confidence.
                    if(useLegalGrounding&&authorities.Count==0&&proposedLegalAuthorities.Count>0)
                    {
                        authorities=proposedLegalAuthorities;
                        logger.LogInformation("LEGAL-TRACE stage=1-proposed branchId={BranchId} branch=\"{Branch}\" proposedLeads={Count} authorities=[{Authorities}]",branch.WideBranchId,branch.DisplayName,proposedLegalAuthorities.Count,string.Join(" | ",proposedLegalAuthorities.Select(a=>$"{a.Query} (kind={a.Kind}, tokens=[{string.Join(",",a.VerificationTokens)}])")));
                    }
                    if(useLegalGrounding)
                    {
                        // STAGE 1 (authority extraction): show whether a named authority was recognized in
                        // the branch text and, if not, that we fall back to a targeted DOCTRINAL query
                        // (decisive doctrinal terms routed to both legal sources) rather than the diluted
                        // whole-question concept query.
                        if(authorities.Count>0)
                            logger.LogInformation("LEGAL-TRACE stage=1-extraction branchId={BranchId} branch=\"{Branch}\" extracted={Count} authorities=[{Authorities}]",branch.WideBranchId,branch.DisplayName,authorities.Count,string.Join(" | ",authorities.Select(a=>$"{a.Query} (kind={a.Kind}, tokens=[{string.Join(",",a.VerificationTokens)}])")));
                        else
                        {
                            var doctrinalQuery=BuildDoctrinalFallbackQuery(request.Query,branch);
                            logger.LogInformation("LEGAL-TRACE stage=1-extraction branchId={BranchId} branch=\"{Branch}\" extracted=0 fallback=DOCTRINAL doctrinalQuery=\"{DoctrinalQuery}\" conceptQuery=\"{ConceptQuery}\"",branch.WideBranchId,branch.DisplayName,doctrinalQuery,conceptQuery);
                        }
                    }
                    if(authorities.Count>0)
                    {
                        var collected=new List<WideExternalKnowledgeSnippet>();
                        // Retrieve ALL resolved authorities (the extractor and concept resolver each cap at 3),
                        // so a branch's decisive authority is never dropped before the mandatory identity gate
                        // just because it ranked third. Every authority still flows through RetrieveStampedAsync's
                        // identity + scope + proposition-support admission gate, so broadening retrieval here only
                        // adds VERIFIED grounding and never admits an unverifiable authority.
                        foreach(var authority in authorities.Take(MaximumAuthoritiesPerBranch))
                        {
                            var attributionQuery=NormalizeQuery($"{authority.Query} {branch.DisplayName}").ToLowerInvariant();
                            collected.AddRange(await RetrieveStampedAsync(branch,authority.Query,attributionQuery,authority.Kind,authority));
                        }
                        // Supplemental proposal leads: previously proposals were only used when a branch named
                        // NO authority, so a branch that already cited a case never attempted the broader
                        // query-level authorities and those proposals stayed permanently UNVERIFIED. Attempt the
                        // unrepresented proposals ONCE on the primary branch (index 0) so every proposed authority
                        // gets a chance to earn verification. Each still clears the SAME identity/support gate, and
                        // the shared retrievalGate + grounding budget bound the extra cost fail-soft.
                        if(useLegalGrounding&&index==0&&proposedLegalAuthorities.Count>0)
                        {
                            foreach(var proposal in proposedLegalAuthorities)
                            {
                                if(authorities.Any(existing=>string.Equals(existing.Query,proposal.Query,StringComparison.OrdinalIgnoreCase)))continue;
                                var proposalAttribution=NormalizeQuery($"{proposal.Query} {branch.DisplayName}").ToLowerInvariant();
                                collected.AddRange(await RetrieveStampedAsync(branch,proposal.Query,proposalAttribution,proposal.Kind,proposal));
                            }
                        }
                        results[index]=collected;
                    }
                    else if(useLegalGrounding)
                    {
                        // Defect C: extraction=0 in the LEGAL context now routes the decisive doctrinal terms
                        // into targeted CourtListener/GovInfo searches (kind=Any queries both sources). If the
                        // doctrinal query yields nothing, fall back once more to the generic concept query so
                        // behavior never regresses below the previous fallback.
                        var doctrinalQuery=BuildDoctrinalFallbackQuery(request.Query,branch);
                        var doctrinalSnippets=await RetrieveStampedAsync(branch,doctrinalQuery,doctrinalQuery,LegalAuthorityKind.Any,null);
                        results[index]=doctrinalSnippets.Count>0
                            ?doctrinalSnippets
                            :await RetrieveStampedAsync(branch,conceptQuery,conceptQuery,LegalAuthorityKind.Any,null);
                    }
                    else
                    {
                        results[index]=await RetrieveStampedAsync(branch,conceptQuery,conceptQuery,LegalAuthorityKind.Any,null);
                    }
                }
                catch(Exception ex)when(!outerToken.IsCancellationRequested)
                {
                    // Fail-soft per branch: one provider failure never discards the other branches' snippets.
                    // Budget-expiry cancellations land here too (outer token still live) so partially
                    // gathered evidence survives. The exception is logged (not swallowed silently) so an
                    // upstream failure — e.g. a Dapper materialization crash in the cache read — is visible
                    // in the LEGAL-TRACE instead of masquerading as a zero-evidence result.
                    logger.LogWarning(ex,"LEGAL-TRACE stage=branch-error branchId={BranchId} branch=\"{Branch}\" budgetExpired={BudgetExpired} message={Message}",branch.WideBranchId,branch.DisplayName,budgetCts.IsCancellationRequested,ex.Message);
                    results[index]=[];
                }
                finally{retrievalGate.Release();}
            }));
            // V3.6.1: two branches can resolve to the SAME retrieval query (display-name overlap),
            // returning identical snippets that would double-count in every score sum. Exact
            // duplicates (same URL for the same query) are collapsed; the same URL retrieved under
            // DIFFERENT branch queries is preserved because snippet.Query drives branch attribution.
            var deduped=results.SelectMany(item=>item??[])
                .DistinctBy(snippet=>$"{snippet.Query}\u0001{snippet.Url}",StringComparer.OrdinalIgnoreCase)
                .ToArray();
            // PHASE TIMING: the grounding phase was the hidden latency sink (25+ minute runs with only
            // ~140s of LLM time), so its wall-clock duration and budget outcome are always logged.
            if(budgetCts.IsCancellationRequested&&!outerToken.IsCancellationRequested)
                logger.LogWarning("LEGAL-TRACE stage=grounding-budget outcome=EXPIRED budgetSeconds={Budget} elapsedSeconds={Elapsed:F1} branches={Branches} snippetsGathered={Snippets}; in-flight retrievals were cancelled fail-soft and the run proceeds with gathered evidence.",groundingBudgetSeconds,phaseStopwatch.Elapsed.TotalSeconds,targets.Length,deduped.Length);
            else
                logger.LogInformation("LEGAL-TRACE stage=grounding-budget outcome=WITHIN_BUDGET budgetSeconds={Budget} elapsedSeconds={Elapsed:F1} branches={Branches} snippetsGathered={Snippets}",groundingBudgetSeconds,phaseStopwatch.Elapsed.TotalSeconds,targets.Length,deduped.Length);
            if(useLegalGrounding)
            {
                // STAGE 10 (final diagnostic): one-line rollup so the FIRST failing stage is obvious.
                var branchCount=targets.Length;
                var totalSnippets=deduped.Length;
                var verifiedAuthorities=deduped.Count(snippet=>snippet.AuthorityIdentityVerified);
                var withBranchId=deduped.Count(snippet=>snippet.BranchId is not null);
                logger.LogInformation("LEGAL-TRACE stage=10-final branches={Branches} totalSnippets={Total} verifiedAuthorities={Verified} withBranchId={WithBranchId}",branchCount,totalSnippets,verifiedAuthorities,withBranchId);
            }
            return deduped;
        }
        catch(Exception)when(!outerToken.IsCancellationRequested)
        {
            return [];
        }
    }

    private async Task<(WideAnswerProposal Proposal,string ProviderCode,string ModelCode)> ComposeAnswerAsync(WideSearchRequest request,IReadOnlyCollection<WideBranchRecord> survivors,IReadOnlyCollection<PoloxiEvidenceDto> ranked,decimal confidence,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,WideQueryContract? queryContract,CancellationToken cancellationToken)
    {
        // V3.14: the fixed query contract is non-negotiable in the final answer.
        var contractContext=(queryContract is null?string.Empty:$"\n{BuildQueryContractContext(queryContract)}")+BuildMatterContextSection();
        // Input budget: the tenant AI safety guard (Intelligence.Safety.MaximumInputCharacters) blocks
        // prompts over the configured limit. The answer system prompt is large and the survivor/evidence
        // sections grow with depth, so every variable section is clamped and, if the assembled user prompt
        // still exceeds the budget, the sections are progressively shrunk instead of failing the search.
        var orderedSurvivors=survivors.OrderBy(branch=>branch.LevelNumber).ThenBy(branch=>branch.SortOrder).ToArray();
        // All interpretive narrowing paths (Level 1 first, then highest confidence) drive real-world reference
        // and interpretive result-set generation; the branch sub-header (Interpretation) is fed to the LLM.
        // Not-prioritized (DORMANT) branches are included so their interpretations still receive full
        // result sets — they render as secondary-importance results, never disappear from the surface.
        var allInterpretiveBranches=survivors.Where(branch=>branch.GroundingStatusCode=="INTERPRETIVE"||branch.BranchStateCode==WideBranchStates.Dormant).OrderBy(branch=>branch.LevelNumber).ThenByDescending(branch=>branch.Confidence).ToArray();
        // Legal EVALUATE decomposes broad L1/L2 interpretive dimensions into atomic L3/L4+ factor propositions
        // that are grounded/evaluated (not tagged INTERPRETIVE/Dormant) and therefore excluded above - which
        // silently caps the Interpretation results surface at L1/L2. For legal runs, seed the numbered paths
        // from EVERY surviving branch that carries an interpretation so every reasoning-hierarchy level through
        // the deepest L-value is represented; the existing level-ascending order and prompt-budget loop are
        // preserved, so this never alters ranking, evidence admission, or scoring.
        if(IsLegalDecisionEvaluationRun)
            allInterpretiveBranches=survivors.Where(branch=>!string.IsNullOrWhiteSpace(branch.Interpretation)).OrderBy(branch=>branch.LevelNumber).ThenByDescending(branch=>branch.Confidence).ToArray();
        // Fallback: a run can produce surviving branches none of which are tagged INTERPRETIVE/Dormant
        // (for example every branch resolved against a capability). Without numbered paths the answer LLM
        // returns zero interpretiveResults and the LLM-knowledge section renders empty - leaving the POLOXI
        // answer inferior to a plain single-shot answer. Seed the numbered paths from the surviving branches
        // that carry an interpretation so the interpretive result sets are still generated. This never alters
        // ranking, evidence admission, or scoring - it only ensures the LLM-knowledge narrowing paths exist.
        if(allInterpretiveBranches.Length==0)
            allInterpretiveBranches=orderedSurvivors.Where(branch=>!string.IsNullOrWhiteSpace(branch.Interpretation)).OrderBy(branch=>branch.LevelNumber).ThenByDescending(branch=>branch.Confidence).ToArray();
        // Interpretive-result budget: normally capped at 10 numbered paths. A legal decision EVALUATE run
        // now decomposes broad L1/L2 dimensions into atomic L3/L4 factors, so a flat cap of 10 would be fully
        // consumed by the L1+L2 dimensions (ordered level-ascending above) and silently drop every atomic
        // factor from the Interpretation results surface even though they exist in the reasoning hierarchy.
        // Raise the cap for legal runs so the deeper atomic levels are represented; the prompt-budget loop
        // below still shrinks interpretiveCount under input pressure, so this can never break the safety guard.
        var interpretiveCap=IsLegalDecisionEvaluationRun?24:10;
        var pathCount=orderedSurvivors.Length;var interpretiveCount=Math.Min(allInterpretiveBranches.Length,interpretiveCap);var evidenceCount=Math.Min(ranked.Count,12);var snippetCount=Math.Min(externalKnowledge.Count,10);var snippetLength=900;
        // The safety guard rejects prompts where systemPrompt.Length + userPrompt.Length exceeds the
        // configured maximum, so the user-prompt budget must reserve room for the (large) system prompt.
        // Fetch it up front and shrink the user prompt against the remaining headroom, never below a floor.
        var systemPrompt=await GetWideSystemPromptAsync(request,IntelligencePromptCodes.WideAnswer,cancellationToken);
        var userPromptBudget=Math.Max(3000,Math.Min(WideUserPromptBudget,WideAnswerInputCeiling-systemPrompt.Length));
        // HIGH IMPACT ordering: the numbered interpretive paths are the ONLY source of interpretiveResults,
        // so they are placed immediately after the question and shrunk LAST. The contract context (query
        // contract + matter snapshot + Domain Pack configuration) is placed at the tail: the pack block is
        // configuration the hierarchy stage already consumed, so for final synthesis it is bounded and, under
        // pressure, dropped whole rather than letting a tail truncation silently cut the interpretive paths.
        var packBudget=AnswerDomainPackBudgetChars;var contractPrefixBudget=ContractContextPrefixBudgetChars;var includePack=true;var includePaths=true;
        WideBranchRecord[] topInterpretiveBranches;string userPrompt;
        while(true)
        {
            var paths=string.Join('\n',orderedSurvivors.Take(pathCount).Select(branch=>$"- L{branch.LevelNumber} {branch.DisplayName} ({branch.GroundingStatusCode}, evidence: {branch.EvidenceCount}, confidence: {branch.Confidence:P0}): {Truncate(branch.Interpretation,300)}"));
            topInterpretiveBranches=SelectLevelBalancedInterpretiveBranches(allInterpretiveBranches,interpretiveCount);
            var topInterpretive=string.Join('\n',topInterpretiveBranches.Select((branch,index)=>$"{index+1}. [L{branch.LevelNumber}] {branch.DisplayName} ({branch.Confidence:P0}): {Truncate(branch.Interpretation,300)}"));
            var grounding=ranked.Count==0?"(no enterprise evidence)":string.Join('\n',ranked.Take(evidenceCount).Select(item=>$"[{item.RankNumber}] {Truncate(item.Title,150)} ({item.EntityTypeCode}): {Truncate(item.Excerpt,300)}"));
            // Clamp each live snippet so external grounding cannot blow the answer prompt past the
            // feature-policy input budget (Tavily content blocks can be several thousand characters).
            var externalGrounding=externalKnowledge.Count==0?"(none)":string.Join('\n',externalKnowledge.Take(snippetCount).Select((snippet,index)=>$"E{index+1}. {Truncate(snippet.Title,150)} ({snippet.Url}, retrieved {snippet.RetrievedDateUtc:yyyy-MM-dd}): {Truncate(snippet.Snippet,snippetLength)}"));
            var boundedContract=BoundContractContext(contractContext,contractPrefixBudget,includePack?packBudget:0);
            var survivingSection=includePaths?$"\nSurviving disambiguation paths:\n{paths}":string.Empty;
            userPrompt=$"Question: {Truncate(request.Query,4000)}\nOverall confidence: {confidence:P0}\nNumbered interpretive narrowing paths ({topInterpretiveBranches.Length} paths - return {topInterpretiveBranches.Length} interpretiveResults entries):\n{(string.IsNullOrEmpty(topInterpretive)?"(none)":topInterpretive)}\nEnterprise evidence:\n{grounding}\nExternal evidence snippets (live web, current figures - use these for TIME_SENSITIVE paths):\n{externalGrounding}{survivingSection}{boundedContract}";
            if(userPrompt.Length<=userPromptBudget)break;
            // Shrink in evidence-preserving order: snippet length, snippet count, surviving-path list,
            // Domain Pack block, contract prefix, evidence; the interpretive paths are reduced only as a last resort.
            if(snippetLength>400){snippetLength=400;continue;}
            if(snippetCount>4){snippetCount=4;continue;}
            if(pathCount>12){pathCount=12;continue;}
            if(packBudget>3000){packBudget=3000;continue;}
            if(includePack){includePack=false;continue;}
            if(contractPrefixBudget>3000){contractPrefixBudget=3000;continue;}
            if(includePaths){includePaths=false;continue;}
            if(evidenceCount>6){evidenceCount=6;continue;}
            if(interpretiveCount>12){interpretiveCount=12;continue;}
            if(interpretiveCount>4){interpretiveCount=4;continue;}
            break;
        }
        // Final hard guard: if even the minimum sections exceed the headroom, truncate so the combined
        // system+user prompt cannot trip the AI safety maximum-input guard. With the ordering above the
        // tail now holds the contract context, never the interpretive paths.
        if(userPrompt.Length>userPromptBudget)
            logger.LogWarning("Wide2 answer prompt still {Length} chars after shrinking (budget {Budget}); tail-truncating the contract context.",userPrompt.Length,userPromptBudget);
        userPrompt=Truncate(userPrompt,userPromptBudget)!;
        VerifyMatterPrompt(userPrompt,"WIDE_ANSWER");
        logger.LogInformation("Wide2 answer prompt assembled: {Length}/{Budget} chars; interpretivePathsSent={Interpretive}/{InterpretiveTotal}; survivingPaths={Paths}; evidence={Evidence}; snippets={Snippets}; domainPackIncluded={Pack}; survivingSectionIncluded={PathsIncluded}.",userPrompt.Length,userPromptBudget,topInterpretiveBranches.Length,allInterpretiveBranches.Length,includePaths?Math.Min(pathCount,orderedSurvivors.Length):0,Math.Min(evidenceCount,ranked.Count),Math.Min(snippetCount,externalKnowledge.Count),includePack,includePaths);
        var result=await aiProviderRouter.GenerateAsync(request.TenantId,AnswerFeatureCode(request),
                systemPrompt,
            userPrompt,
            AnswerSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"WIDE_ANSWER",null,request.CorrelationId,"Intelligent Search Wide"),SynthesisModel(request),cancellationToken);
        return (JsonSerializer.Deserialize<WideAnswerProposal>(result.Content,JsonOptions)??throw new ValidationException("The Wide answer response was empty."),result.ProviderCode,result.ModelCode);
    }

    private static WideBranchRecord[] MaterializeBranches(IReadOnlyCollection<WideProposedBranch> proposed,Guid executionId,Guid tenantId,int levelNumber,IReadOnlyDictionary<string,WideBranchRecord> parentsByCode,WideConfiguration configuration,bool deterministic=false)=>
        // The per-level cap guards LLM over-generation. Deterministic Domain Pack branches are DB-backed
        // (every active Dimension at L1, every present evidence/concept at L2) and must not be truncated
        // by it — otherwise MaximumBranchesPerLevel (5) silently collapses 38 dimensions to 5.
        (deterministic?(proposed??[]):(proposed??[]).Take(configuration.MaximumBranchesPerLevel*Math.Max(parentsByCode.Count,1))).Select((branch,index)=>
        {
            Guid? parentId=branch.ParentBranchCode is not null&&parentsByCode.TryGetValue(NormalizeCode(branch.ParentBranchCode),out var parent)?parent.WideBranchId:null;
            // Calibration guard: LLM self-reported confidence is capped at 0.9 for interpretive (ungrounded)
            // branches and may never exceed the parent's confidence, so deeper levels cannot all show 100%.
            var ceiling=string.IsNullOrWhiteSpace(branch.CapabilityCode)?0.9m:1m;
            var parentRecord=branch.ParentBranchCode is not null&&parentsByCode.TryGetValue(NormalizeCode(branch.ParentBranchCode),out var parentForConfidence)?parentForConfidence:null;
            var confidence=Math.Clamp(branch.Confidence,0,Math.Min(ceiling,parentRecord?.Confidence??ceiling));
            // Clamp LLM free text to POLOXI.WideBranch column lengths (DB is the source of truth).
            // V2.3: semantic type defaults to ALTERNATIVE (backward compatible) unless the LLM
            // explicitly classified the branch as a DIMENSION (jointly valid evaluation criterion).
            var semanticType=string.Equals(branch.SemanticType?.Trim(),WideBranchSemanticTypes.Dimension,StringComparison.OrdinalIgnoreCase)?WideBranchSemanticTypes.Dimension:WideBranchSemanticTypes.Alternative;
            var branchRole=NormalizeBranchRole(branch.BranchRole);
            return new WideBranchRecord(Guid.NewGuid(),executionId,parentId,tenantId,levelNumber,Truncate(NormalizeCode(branch.BranchCode),120)??string.Empty,Truncate(branch.DisplayName?.Trim(),300)??string.Empty,Truncate(branch.Interpretation?.Trim(),1000)??string.Empty,Truncate(branch.CapabilityCode?.Trim(),100),Truncate(branch.SearchText?.Trim(),400),"PENDING",0,confidence,branch.ContinueNarrowing,Truncate(branch.StopReason?.Trim(),50),false,null,index+1){SemanticTypeCode=semanticType,BranchRoleCode=branchRole};
        }).ToArray();

    private static string NormalizeBranchRole(string? branchRole)=>branchRole?.Trim().ToUpperInvariant() switch
    {
        WideBranchRoles.HardConstraint=>WideBranchRoles.HardConstraint,
        WideBranchRoles.Guardrail=>WideBranchRoles.Guardrail,
        WideBranchRoles.Context=>WideBranchRoles.Context,
        _=>WideBranchRoles.Preference
    };

    // Use Domain Pack mode: deterministic Level-1 branches built from the resolved DB pack Dimensions
    // instead of the LLM intent output. Each Dimension is a DIMENSION-typed branch (jointly valid
    // evaluation axis). Codes are DIM_-prefixed so they never collide with LLM-emitted codes. A neutral
    // 0.8 interpretation prior keeps branches ACTIVE while staying under the interpretive ceiling (0.9),
    // and ContinueNarrowing is true so the LLM still generates L3+ beneath them.
    private IReadOnlyList<WideProposedBranch> BuildDomainPackLevel1Branches()=>
        _packDimensions
            .Where(d=>!string.IsNullOrWhiteSpace(d.DimensionCode))
            .Select(d=>new WideProposedBranch(
                $"DIM_{d.DimensionCode}",
                string.IsNullOrWhiteSpace(d.Name)?d.DimensionCode:d.Name,
                d.Description??string.Empty,
                null,null,DomainPackInterpretationPrior(d.PoloxiImportanceScore),true,null,null)
            {
                SemanticType=WideBranchSemanticTypes.Dimension,
            })
            .ToArray();

    // Maps a DB-backed advisory POLOXI importance score (0.0–1.0, migration 0407) onto the interpretive
    // band [0.50, 0.90] used by deterministic Domain Pack branches: important nodes stay firmly ACTIVE
    // while remaining under the interpretive ceiling (0.9). A missing score falls back to the neutral 0.8
    // prior so behaviour is unchanged for packs without scoring. This is an advisory ordering prior only;
    // POLOXI Core still owns all authoritative scoring and competition.
    private static decimal DomainPackInterpretationPrior(decimal? importanceScore)
    {
        if(importanceScore is not { } score)
            return 0.8m;
        var clamped=score<0m?0m:score>1m?1m:score;
        return 0.50m+(clamped*0.40m);
    }

    // Use Domain Pack mode: deterministic Level-2 children for a single parent Dimension branch, built
    // from the DB Concepts (factors) and EvidenceTypes that reference that DimensionCode. Both kinds are
    // L2 siblings under the Dimension per the table relationships. Concept codes are CPT_-prefixed and
    // evidence codes EVD_-prefixed so they stay globally unique. ParentBranchCode is the dimension's
    // DIM_ code so MaterializeBranches attaches them to the correct parent.
    // Option 5: EVERY configured active target is materialized. Document presence is a SIGNAL (ordering,
    // gap reporting, scope ledger) and never an admission gate. The only exclusion is a conditional DB
    // relevance rule (EXCLUDE) whose matter signal actually fires; every decision is written to the scope
    // ledger so the run can prove complete coverage of the configured catalog.
    private IReadOnlyList<WideProposedBranch> BuildDomainPackLevel2Branches(string dimensionCode)
    {
        if(string.IsNullOrWhiteSpace(dimensionCode))
            return [];
        var parentCode=$"DIM_{dimensionCode}";
        var children=new List<WideProposedBranch>();
        var excluded=0;
        var deterministicExcluded=0;
        var conceptsByCode=_packConcepts.GroupBy(c=>c.ConceptCode,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase);
        foreach(var concept in _packConcepts.Where(c=>string.Equals(c.DimensionCode,dimensionCode,StringComparison.OrdinalIgnoreCase)))
        {
            var rule=ResolveRelevanceRule("CONCEPT",concept.ConceptCode);
            var code=$"CPT_{concept.ConceptCode}";
            var name=string.IsNullOrWhiteSpace(concept.Name)?concept.ConceptCode:concept.Name;
            if(string.Equals(_resolvedDomainPackCode,"REAL_PROPERTY",StringComparison.OrdinalIgnoreCase)
                && !RealPropertyScope.MatchesSubtype(concept.MatterTypeCode,_matterDomainPackMatterTypeCode))
            {
                deterministicExcluded++;
                _deterministicExclusions[concept.ConceptCode]="SUBTYPE_MISMATCH: configured Real Property concept belongs to another canonical subtype.";
                RecordScope(code,"CONCEPT",concept.ConceptCode,dimensionCode,name,WideScopeStatuses.ExcludedDeterministic,"SYSTEM",_deterministicExclusions[concept.ConceptCode],false,concept.IsRequiredCoverage,false);
                continue;
            }
            if(rule is{EffectCode:"EXCLUDE"}){excluded++;RecordScope(code,"CONCEPT",concept.ConceptCode,dimensionCode,name,WideScopeStatuses.ExcludedByRule,"RULE",rule.Reason??$"{rule.SignalKindCode}={rule.SignalValue}",false,concept.IsRequiredCoverage,false);continue;}
            var eligibility=DomainPackScopeEligibility.EvaluateConcept(concept,_matterJurisdiction,_packConceptRelations,conceptsByCode);
            if(!eligibility.IsEligible){deterministicExcluded++;_deterministicExclusions[concept.ConceptCode]=$"{eligibility.ExclusionCode}: {eligibility.Reason}";RecordScope(code,"CONCEPT",concept.ConceptCode,dimensionCode,name,WideScopeStatuses.ExcludedDeterministic,"SYSTEM",_deterministicExclusions[concept.ConceptCode],false,concept.IsRequiredCoverage,false);continue;}
            RecordScope(code,"CONCEPT",concept.ConceptCode,dimensionCode,name,WideScopeStatuses.InScope,rule is null?"DEFAULT":"RULE",rule?.Reason,rule is{EffectCode:"PRIORITIZE"},concept.IsRequiredCoverage,DomainPackEvidencePresenceMatcher.NormalizeCorpusTokens(name).Any(_matterPresenceTokens.Contains));
            children.Add(new WideProposedBranch(code,name,concept.Description??string.Empty,null,null,0.8m,true,null,parentCode));
        }
        var present=0;
        foreach(var evidence in _packEvidenceTypes.Where(e=>string.Equals(e.DimensionCode,dimensionCode,StringComparison.OrdinalIgnoreCase)))
        {
            var rule=ResolveRelevanceRule("EVIDENCE_TYPE",evidence.EvidenceTypeCode);
            var code=$"EVD_{evidence.EvidenceTypeCode}";
            var name=string.IsNullOrWhiteSpace(evidence.Name)?evidence.EvidenceTypeCode:evidence.Name;
            if(rule is{EffectCode:"EXCLUDE"}){excluded++;RecordScope(code,"EVIDENCE_TYPE",evidence.EvidenceTypeCode,dimensionCode,name,WideScopeStatuses.ExcludedByRule,"RULE",rule.Reason??$"{rule.SignalKindCode}={rule.SignalValue}",false,evidence.IsRequiredCoverage,false);continue;}
            var eligibility=DomainPackScopeEligibility.EvaluateEvidenceType(evidence,_matterIncidentFamilies);
            if(!eligibility.IsEligible){deterministicExcluded++;_deterministicExclusions[evidence.EvidenceTypeCode]=$"{eligibility.ExclusionCode}: {eligibility.Reason}";RecordScope(code,"EVIDENCE_TYPE",evidence.EvidenceTypeCode,dimensionCode,name,WideScopeStatuses.ExcludedDeterministic,"SYSTEM",_deterministicExclusions[evidence.EvidenceTypeCode],false,evidence.IsRequiredCoverage,false);continue;}
            // 0455/0461: deterministic matter-type gate from the normalized junction. A bound subtype narrows to
            // that subtype; an unbound matter still excludes types tagged only to OTHER matter types' subtypes
            // (broad-type catalog lookup). Required-coverage types are never excluded; untagged types stay eligible.
            if(!evidence.IsRequiredCoverage)
            {
                var matterTypeEligibility=DomainPackScopeEligibility.EvaluateEvidenceTypeMatterType(evidence,_matterDomainPackMatterTypeCode,_matterTypeSubtypeCodes);
                if(!matterTypeEligibility.IsEligible){deterministicExcluded++;_deterministicExclusions[evidence.EvidenceTypeCode]=$"{matterTypeEligibility.ExclusionCode}: {matterTypeEligibility.Reason}";RecordScope(code,"EVIDENCE_TYPE",evidence.EvidenceTypeCode,dimensionCode,name,WideScopeStatuses.ExcludedDeterministic,"SYSTEM",_deterministicExclusions[evidence.EvidenceTypeCode],false,evidence.IsRequiredCoverage,false);continue;}
            }
            // DocumentPresent is INDEPENDENT of lexical/passage matching: only a DIRECT classification of an
            // uploaded document proves a document of this type exists. Lexical presence stays an ordering signal.
            var isPresent=_matterDocumentEvidenceTypeCodes.Contains(evidence.EvidenceTypeCode);
            if(isPresent)present++;
            RecordScope(code,"EVIDENCE_TYPE",evidence.EvidenceTypeCode,dimensionCode,name,WideScopeStatuses.InScope,rule is null?"DEFAULT":"RULE",rule?.Reason,rule is{EffectCode:"PRIORITIZE"},evidence.IsRequiredCoverage,isPresent);
            children.Add(new WideProposedBranch(code,name,evidence.Description??string.Empty,null,null,DomainPackInterpretationPrior(evidence.PoloxiImportanceScore),true,null,parentCode));
        }
        logger.LogInformation("Wide2 Domain Pack L2 for {Dimension}: materialized={Materialized} documentPresent={Present} excludedByRule={Excluded} excludedDeterministic={Deterministic}.",dimensionCode,children.Count,present,excluded,deterministicExcluded);
        return children;
    }

    // Option 5: highest-priority ACTIVE rule for a target whose matter signal fires. KEYWORD/CLAIM/DEFENSE/
    // MATTER_TYPE/JURISDICTION/PROFILE_FIELD signals are satisfied when every token of SignalValue appears in
    // the matter presence corpus; DOCUMENT_PRESENT fires when the named evidence type was directly classified
    // on an uploaded document. A rule with an unmet signal is inert, so pack membership alone never excludes.
    private DecisionDomainPackRelevanceRuleDto? ResolveRelevanceRule(string targetKind,string targetCode)
    {
        if(_packRelevanceRules.Count==0)return null;
        foreach(var rule in _packRelevanceRules.Where(r=>string.Equals(r.TargetKindCode,targetKind,StringComparison.OrdinalIgnoreCase)&&string.Equals(r.TargetCode,targetCode,StringComparison.OrdinalIgnoreCase)).OrderBy(r=>r.Priority))
        {
            var fires=string.Equals(rule.SignalKindCode,"DOCUMENT_PRESENT",StringComparison.OrdinalIgnoreCase)
                ?_matterDocumentEvidenceTypeCodes.Contains(rule.SignalValue)
                :DomainPackEvidencePresenceMatcher.NormalizeCorpusTokens(rule.SignalValue) is{Count:>0}tokens&&tokens.All(_matterPresenceTokens.Contains);
            if(fires)return rule;
        }
        return null;
    }

    private void RecordScope(string branchCode,string targetKind,string targetCode,string dimensionCode,string displayName,string status,string decidedBy,string? reason,bool prioritized,bool required,bool documentPresent)
    {
        _scopePassageCounts.TryGetValue(targetCode,out var passageCount);
        _scopeLedgerByBranchCode[NormalizeCode(branchCode)]=_scopeLedger.Count;
        _scopeLedger.Add(new WideBranchScopeRecord(Guid.NewGuid(),Guid.Empty,null,Guid.Empty,targetKind,Truncate(targetCode,120)!,Truncate(dimensionCode,120)!,Truncate(displayName,300)!,status,decidedBy,Truncate(reason,1000),prioritized,required,documentPresent,passageCount,null,null,_scopeLedger.Count+1));
    }

    // Aggregates every matter-side signal into the presence corpus consulted by BuildDomainPackLevel2Branches:
    // all Matter Context Snapshot fields (Decision incl. Description, Legal scope, PI profile, Facts, every
    // per-entry Evidence row), the uploaded-document evidence graph (summaries, passages, propositions, and
    // DIRECT EvidenceTypeCode classifications), and the enterprise retrieval evidence pool. Fail-soft: a
    // repository failure leaves the already-collected signals in place and is logged.
    private async Task BuildMatterEvidencePresenceSignalsAsync(WideSearchRequest request,IReadOnlyCollection<PoloxiEvidenceDto> retrievalEvidence,CancellationToken cancellationToken)
    {
        var texts=new List<string?>{request.Query};
        var directCodes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(_matterContext is{}snapshot)
            foreach(var field in snapshot.Decision.Concat(snapshot.LegalScope).Concat(snapshot.PersonalInjuryProfile).Concat(snapshot.Facts).Concat(snapshot.Evidence))
                if(field.HasValue){texts.Add(field.Label);texts.Add(field.Value);}
        foreach(var item in retrievalEvidence){texts.Add(item.Title);texts.Add(item.Excerpt);}
        if(request.MatterId is{}matterId)
        {
            try
            {
                var graph=await documentCorpusRepository.GetMatterEvidenceGraphAsync(request.TenantId,matterId,cancellationToken);
                // Option 5: keep the passage-bearing graph items as the run-level passage index so every L3
                // batch references the SAME extracted passages by stable id (extract once, reuse everywhere).
                _matterPassageIndex=graph.Evidence.Where(item=>item.LegalDocumentPassageId is not null&&!string.IsNullOrWhiteSpace(item.PassageText)).ToArray();
                foreach(var group in _matterPassageIndex.Where(item=>!string.IsNullOrWhiteSpace(item.EvidenceTypeCode)).GroupBy(item=>item.EvidenceTypeCode!,StringComparer.OrdinalIgnoreCase))
                    _scopePassageCounts[group.Key]=group.Select(item=>item.LegalDocumentPassageId!.Value).Distinct().Count();
                foreach(var item in graph.Evidence)
                {
                    if(!string.IsNullOrWhiteSpace(item.EvidenceTypeCode))directCodes.Add(item.EvidenceTypeCode);
                    texts.Add(item.Summary);texts.Add(item.PassageText);texts.Add(item.DocumentFileName);texts.Add(item.DocumentTypeCode);
                }
                foreach(var proposition in graph.Propositions)texts.Add(proposition.PropositionText);
                foreach(var assertion in graph.SourceAssertions)texts.Add(assertion.QuotedText);
                // 0448: verification is a property of VERIFIED source assertions anchored to a classified evidence item;
                // passage mapping, LLM score and DocumentPresent never contribute here.
                var evidenceTypeByItem=graph.Evidence.Where(item=>!string.IsNullOrWhiteSpace(item.EvidenceTypeCode)).GroupBy(item=>item.LegalEvidenceItemId).ToDictionary(g=>g.Key,g=>g.First().EvidenceTypeCode);
                foreach(var assertion in graph.SourceAssertions)
                {
                    if(!string.Equals(assertion.VerificationStateCode,LegalSourceAssertionStates.Verified,StringComparison.OrdinalIgnoreCase)||assertion.LegalEvidenceItemId is not{}itemId)continue;
                    if(!evidenceTypeByItem.TryGetValue(itemId,out var code))continue;
                    _verifiedAssertionCountsByEvidenceType[code]=_verifiedAssertionCountsByEvidenceType.GetValueOrDefault(code)+1;
                }
            }
            catch(Exception ex)when(!cancellationToken.IsCancellationRequested){logger.LogWarning(ex,"Wide2 Domain Pack presence signals: document evidence graph unavailable for matter {MatterId}; using matter/profile/retrieval signals only.",matterId);}
        }
        _matterPresenceTokens=DomainPackEvidencePresenceMatcher.NormalizeCorpusTokens(DomainPackEvidencePresenceMatcher.BuildCorpus(texts)).ToHashSet(StringComparer.Ordinal);
        // Catalog-membership guard: a direct document classification only counts as a Domain Pack signal when
        // its code is a configured Evidence Type of the resolved pack. Non-catalog codes are logged (not dropped
        // from the corpus tokens) so classifier drift is visible instead of silently missing the 0.35 signal.
        var catalogCodes=_packEvidenceTypes.Select(e=>e.EvidenceTypeCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nonCatalog=catalogCodes.Count==0?[]:directCodes.Where(code=>!catalogCodes.Contains(code)).ToArray();
        if(nonCatalog.Length>0)logger.LogWarning("Wide2 Domain Pack presence signals for matter {MatterId}: {Count} direct document EvidenceTypeCode(s) are not in the resolved pack catalog and will not fire the direct-classification signal: {Codes}.",request.MatterId,nonCatalog.Length,string.Join(", ",nonCatalog.Take(12)));
        _matterDocumentEvidenceTypeCodes=catalogCodes.Count==0?directCodes:directCodes.Where(catalogCodes.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
        logger.LogInformation("Wide2 Domain Pack presence signals for matter {MatterId}: tokens={Tokens} directEvidenceTypeCodes={DirectCodes} retrievalItems={Retrieval}.",request.MatterId,_matterPresenceTokens.Count,directCodes.Count,retrievalEvidence.Count);
    }

    private static IReadOnlyCollection<WideCandidateBranchEvidence> MergeMissingBranchScores(IReadOnlyCollection<WideCandidateBranchEvidence> existing,IReadOnlyCollection<WideCandidateBranchEvidence> incoming,IReadOnlyCollection<WideBranchRecord> branches)
    {
        var branchLookup=branches.GroupBy(branch=>branch.DisplayName.Trim(),StringComparer.OrdinalIgnoreCase).ToDictionary(group=>group.Key,group=>group.First().WideBranchId,StringComparer.OrdinalIgnoreCase);
        var merged=existing.ToList();
        var existingBranchIds=existing.Where(score=>branchLookup.ContainsKey(score.BranchDisplayName.Trim())).Select(score=>branchLookup[score.BranchDisplayName.Trim()]).ToHashSet();
        foreach(var score in incoming)
        {
            if(!branchLookup.TryGetValue(score.BranchDisplayName.Trim(),out var branchId)||existingBranchIds.Contains(branchId))continue;
            merged.Add(score);
            existingBranchIds.Add(branchId);
        }
        return merged;
    }

    private static string? Truncate(string? value,int maximumLength)=>value is null||value.Length<=maximumLength?value:value[..maximumLength];

    // V2.8.4: clarification option labels are recognition prompts, not paragraphs — first sentence,
    // capped, so choices scan like "Business banking / fintech for startups" rather than an essay.
    private static string TrimDescription(string? detail)
    {
        if(string.IsNullOrWhiteSpace(detail))return string.Empty;
        var firstSentence=detail.Split(['.','!','?'],2)[0].Trim();
        return firstSentence.Length<=120?firstSentence:firstSentence[..117]+"...";
    }

    // V2.8.5 answer→candidate reweighting: the user's clarification answer is direct intent evidence.
    // Token overlap between the answer and each candidate's name/detail produces a deterministic
    // composite boost (up to +35% relative), then candidates are re-ranked. Zero-LLM by design so the
    // user's stated choice reliably moves the ranking even when the re-executed evidence run is noisy.
    // V2.9 Answer Composer: translate the Candidate × Branch outcome into a presentation contract.
    // Everything is computed deterministically from data the engine already produced — the composer
    // NEVER reranks, invents evidence, or resolves uncertainty POLOXI did not resolve. The presentation
    // layer's job narrows to: communicate POLOXI's decision clearly and faithfully.
    // Branch display names are phrased for the reasoning hierarchy ("Best by Quality of Life",
    // "Best in terms of affordability and cost of living"). On ranking cards those prefixes read
    // as noise ("Best for: Best by Quality of Life"), so strip the leading qualifier phrasing and
    // title-shape the remainder into a clean dimension label ("Quality of Life").
    private static string HumanizeDimensionName(string displayName)
    {
        var name=displayName.Trim();
        string[] prefixes=["best in terms of ","best by ","best for ","best on ","ranked by ","evaluated by ","evaluated on ","based on "];
        foreach(var prefix in prefixes)
        {
            if(name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)){name=name[prefix.Length..].Trim();break;}
        }
        return name.Length==0?displayName.Trim():char.ToUpperInvariant(name[0])+name[1..];
    }

    private static string HamrcFamilyKey(string displayName)
    {
        var humanized=HumanizeDimensionName(displayName);
        var separator=humanized.IndexOf(':');
        var family=separator>0?humanized[..separator]:humanized;
        return family.Trim();
    }

    private static string NormalizeBranchDisplayKey(string displayName)
    {
        var value=displayName.Trim();
        value=System.Text.RegularExpressions.Regex.Replace(value,@"^L\d+\s*(?:·|-|:)?\s*",string.Empty,System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant).Trim();
        return value;
    }

    private static Dictionary<string,WideBranchRecord> BuildBranchDisplayLookup(IReadOnlyCollection<WideBranchRecord> branches)=>
        branches.GroupBy(branch=>NormalizeBranchDisplayKey(branch.DisplayName),StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group=>group.Key,group=>group.OrderBy(branch=>branch.LevelNumber).First(),StringComparer.OrdinalIgnoreCase);

    private static WideBranchRecord? ResolveBranchForReason(string displayName,IReadOnlyDictionary<string,WideBranchRecord> branchLookup)
    {
        var key=NormalizeBranchDisplayKey(displayName);
        if(branchLookup.TryGetValue(key,out var exact))return exact;
        var partial=branchLookup.Where(entry=>entry.Key.Contains(key,StringComparison.OrdinalIgnoreCase)||key.Contains(entry.Key,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return partial.Length==1?partial[0].Value:null;
    }

    private static WideBranchRecord ResolveReasonFamilyBranch(WideBranchRecord branch,IReadOnlyDictionary<Guid,WideBranchRecord> branchesById)
    {
        var current=branch;
        while(current.ParentWideBranchId is Guid parentId&&branchesById.TryGetValue(parentId,out var parent))current=parent;
        return current;
    }

    private static IReadOnlyList<WideDimensionScoreDto> CompressReasonScores(IReadOnlyCollection<WideCandidateBranchScoreDto> scores,IReadOnlyCollection<WideBranchRecord>? hierarchy=null)
    {
        if(scores.Count==0)return [];
        if(hierarchy is{Count:>0})
        {
            var lookup=BuildBranchDisplayLookup(hierarchy);
            var byId=hierarchy.GroupBy(branch=>branch.WideBranchId).ToDictionary(group=>group.Key,group=>group.First());
            var hierarchyCompressed=scores
                .Select(score=>(Score:score,Branch:ResolveBranchForReason(score.BranchDisplayName,lookup)))
                .Where(item=>item.Branch is not null)
                .GroupBy(item=>ResolveReasonFamilyBranch(item.Branch!,byId).WideBranchId)
                .Select(group=>
                {
                    var family=ResolveReasonFamilyBranch(group.First().Branch!,byId);
                    var direct=group.FirstOrDefault(item=>item.Branch!.WideBranchId==family.WideBranchId).Score;
                    var familyScore=direct is not null?direct.EvidenceScore:group.Average(item=>item.Score.EvidenceScore);
                    return new WideDimensionScoreDto(HumanizeDimensionName(family.DisplayName),Math.Clamp(familyScore,0,1));
                })
                .OrderByDescending(score=>score.Score)
                .ToArray();
            if(hierarchyCompressed.Length>0)return hierarchyCompressed;
        }
        var childNames=scores.SelectMany(score=>score.ChildScores.Select(child=>HumanizeDimensionName(child.BranchDisplayName))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var independent=scores
            .Where(score=>score.ChildScores.Count>0||!childNames.Contains(HumanizeDimensionName(score.BranchDisplayName)))
            .GroupBy(score=>HamrcFamilyKey(score.BranchDisplayName),StringComparer.OrdinalIgnoreCase)
            .Select(group=>
            {
                var preferred=group.OrderByDescending(score=>score.ChildScores.Count>0).ThenByDescending(score=>score.EvidenceScore).First();
                return new WideDimensionScoreDto(HumanizeDimensionName(preferred.BranchDisplayName),preferred.EvidenceScore);
            })
            .OrderByDescending(score=>score.Score)
            .ToArray();
        if(independent.Length>0)return independent;
        return scores.GroupBy(score=>HumanizeDimensionName(score.BranchDisplayName),StringComparer.OrdinalIgnoreCase)
            .Select(group=>new WideDimensionScoreDto(group.Key,group.Max(score=>score.EvidenceScore)))
            .OrderByDescending(score=>score.Score)
            .ToArray();
    }

    private static Dictionary<string,decimal> CompressReasonScoreMap(IReadOnlyCollection<WideCandidateBranchScoreDto> scores,IReadOnlyCollection<WideBranchRecord>? hierarchy=null)=>
        CompressReasonScores(scores,hierarchy).ToDictionary(score=>score.DimensionName,score=>score.Score,StringComparer.OrdinalIgnoreCase);

    private static string BuildWinnerBoundFinalAnswer(WideCandidateDto[] topCandidates,WideQueryContract? queryContract,WideEntropyResult finalEntropy,decimal? decisionConfidence,decimal? winnerStability,decimal? topKStability,decimal decisionEvidenceCoverage,IReadOnlyCollection<WideBranchRecord>? hierarchy=null)
    {
        var winner=topCandidates[0];
        var requestedCount=Math.Clamp(queryContract?.RequestedCount??topCandidates.Length,1,topCandidates.Length);
        var lockedRanking=string.Join(" ",topCandidates.Take(requestedCount).Select((candidate,index)=>$"{index+1}. {candidate.DisplayName} ({candidate.CompositeScore:P0})."));
        var runnerUp=topCandidates.Length>1?topCandidates[1]:null;
        var margin=runnerUp is null?1m:Math.Clamp(winner.CompositeScore-runnerUp.CompositeScore,0,1);
        var compressedWinnerScores=CompressReasonScores(winner.BranchScores,hierarchy).ToArray();
        var leadingScores=compressedWinnerScores.Where(score=>score.Score>.05m).Take(3).Select(score=>$"{score.DimensionName} ({score.Score:P0})").ToArray();
        // Trade-offs are the winner's genuinely LOWEST dimensions (excluding the ones already cited
        // as strengths) — never a tail slice of the high-score list, which misreported 100% scores
        // as weaknesses while hiding real 0% gaps.
        var leadingNames=compressedWinnerScores.Where(score=>score.Score>.05m).Take(3).Select(score=>score.DimensionName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var weakerScores=compressedWinnerScores.Where(score=>!leadingNames.Contains(score.DimensionName)).OrderBy(score=>score.Score).Take(2).Where(score=>score.Score<.5m).Select(score=>$"{score.DimensionName} ({score.Score:P0})").ToArray();
        var stabilitySentence=winnerStability switch
        {
            null=>"Ranking stability could not be measured for this run.",
            <=.05m=>"The hierarchy settled, but the candidate ranking did not stabilize; the current leader remains highly sensitive to additional evidence or weighting changes.",
            <.60m=>"The candidate ranking has limited stability, so the winner should be treated as a current evidence-weighted leader rather than a settled recommendation.",
            _=>"The candidate ranking was stable across measurement rounds, which supports the final ordering."
        };
        var confidenceText=decisionConfidence is null?"not separately computed":decisionConfidence.Value.ToString("P0");
        var rankingCertainty=Math.Clamp(1m-finalEntropy.NormalizedEntropy,0,1);
        var builder=new StringBuilder();
        builder.Append("Final ranking (deterministic): ").Append(lockedRanking).AppendLine().AppendLine();
        builder.Append(winner.DisplayName).Append(" is the immutable POLOXI winner for this execution because the deterministic Candidate × Branch competition scored it highest at ").Append(winner.CompositeScore.ToString("P0")).Append('.');
        if(runnerUp is not null)builder.Append(' ').Append(runnerUp.DisplayName).Append(" was next at ").Append(runnerUp.CompositeScore.ToString("P0")).Append(", a margin of ").Append(margin.ToString("P1")).Append('.');
        builder.AppendLine().AppendLine();
        builder.Append("Why ").Append(winner.DisplayName).Append(" won: ");
        builder.Append(leadingScores.Length>0?$"its strongest deciding dimensions were {string.Join(", ",leadingScores)}.":"it had the strongest composite score across the surviving interpretation paths.");
        if(weakerScores.Length>0)builder.Append(" Its weaker trade-off areas were ").Append(string.Join(", ",weakerScores)).Append('.');
        if(!string.IsNullOrWhiteSpace(winner.Detail))builder.Append(' ').Append(TrimDescription(winner.Detail));
        builder.AppendLine().AppendLine();
        builder.Append(stabilitySentence).Append(' ')
            .Append("Decision evidence confidence is ").Append(confidenceText)
            .Append(", ranking certainty is ").Append(rankingCertainty.ToString("P0"))
            .Append(", remaining ranking uncertainty is ").Append(finalEntropy.NormalizedEntropy.ToString("P0"))
            .Append(", and decision-dimension coverage is ").Append(decisionEvidenceCoverage.ToString("P0")).Append('.');
        if(topCandidates.Length>1)
        {
            var alternatives=string.Join("; ",topCandidates.Skip(1).Take(4).Select(candidate=>$"{candidate.DisplayName} ({candidate.CompositeScore:P0})"));
            builder.AppendLine().AppendLine().Append("Other ranked candidates remained competitive but did not win under the locked scoring: ").Append(alternatives).Append('.');
        }
        if(topKStability is not null)builder.Append(" Top-3 stability measured ").Append(topKStability.Value.ToString("P0")).Append('.');
        return builder.ToString();
    }

    private static string BuildPoloxiFullAnswer(string? llmAnswer,WideQueryContract? queryContract,IReadOnlyCollection<WideAmbiguityGroupDto> ambiguityGroups,WideCandidateDto[] topCandidates,WideEntropyResult finalEntropy,decimal? decisionConfidence,decimal? winnerStability,decimal? topKStability,decimal decisionEvidenceCoverage,string answerStatus,IReadOnlyCollection<WideBranchRecord>? hierarchy=null)
    {
        if(answerStatus=="USER_CLARIFICATION_REQUIRED")return string.IsNullOrWhiteSpace(llmAnswer)?"POLOXI needs one clarification before it can responsibly complete this answer.":llmAnswer;
        var groups=ambiguityGroups.OrderByDescending(group=>group.Confidence).ToArray();
        var hasMaterialGroups=groups.Length>1;
        var hasSafetyRisk=groups.Any(group=>group.SafetyRiskCode is "POSSIBLE" or "MEDIUM" or "HIGH")||queryContract?.SafetyRiskCode is "POSSIBLE" or "MEDIUM" or "HIGH"||queryContract?.IsSafetySensitive==true;
        if(topCandidates.Length>0&&string.Equals(queryContract?.AnswerKind,AnswerKindEntityRanking,StringComparison.OrdinalIgnoreCase))return ValidateWinnerBoundFinalAnswer(BuildWinnerBoundFinalAnswer(topCandidates,queryContract,finalEntropy,decisionConfidence,winnerStability,topKStability,decisionEvidenceCoverage,hierarchy),topCandidates,queryContract,finalEntropy,decisionConfidence,winnerStability,topKStability,decisionEvidenceCoverage,hierarchy);
        if(hasMaterialGroups)return BuildGroupedAmbiguityFullAnswer(groups,queryContract,hasSafetyRisk,topCandidates,finalEntropy,decisionConfidence,decisionEvidenceCoverage);
        if(topCandidates.Length>0)return ValidateWinnerBoundFinalAnswer(BuildWinnerBoundFinalAnswer(topCandidates,queryContract,finalEntropy,decisionConfidence,winnerStability,topKStability,decisionEvidenceCoverage,hierarchy),topCandidates,queryContract,finalEntropy,decisionConfidence,winnerStability,topKStability,decisionEvidenceCoverage,hierarchy);
        if(queryContract?.AnswerKind is AnswerKindDiagnosticProcedure or AnswerKindTechnicalRecommendation)
            return BuildProcedureFullAnswer(llmAnswer,queryContract,hasSafetyRisk);
        return string.IsNullOrWhiteSpace(llmAnswer)?"POLOXI completed the analysis, but no final prose was returned by the answer composer.":llmAnswer;
    }

    private static string BuildGroupedAmbiguityFullAnswer(WideAmbiguityGroupDto[] groups,WideQueryContract? queryContract,bool hasSafetyRisk,WideCandidateDto[] topCandidates,WideEntropyResult finalEntropy,decimal? decisionConfidence,decimal decisionEvidenceCoverage)
    {
        var topGroup=groups[0];
        var builder=new StringBuilder();
        builder.Append("POLOXI found ").Append(groups.Length).Append(" plausible meaning").Append(groups.Length==1?string.Empty:"s").Append(" for this query and analyzed each meaning separately.").AppendLine().AppendLine();
        if(hasSafetyRisk)
            builder.Append("Safety note: one or more interpretations may involve real-world safety risk. Do not perform physical, medical, legal, structural, electrical, or other hazardous actions from this answer alone; use qualified professionals or authoritative guidance where applicable.").AppendLine().AppendLine();
        builder.Append("Most supported interpretation: ").Append(topGroup.DisplayName).Append(" (").Append(topGroup.Confidence.ToString("P0")).Append("). ");
        builder.Append(TrimDescription(topGroup.Summary??topGroup.Interpretation)).AppendLine().AppendLine();
        builder.Append("Other plausible meanings considered:").AppendLine();
        foreach(var group in groups.Skip(1).Take(6))
            builder.Append("- ").Append(group.DisplayName).Append(" (").Append(group.Confidence.ToString("P0")).Append("): ").Append(TrimDescription(group.Summary??group.Interpretation)).AppendLine();
        builder.AppendLine();
        if(topCandidates.Length>0&&string.Equals(queryContract?.AnswerKind,AnswerKindEntityRanking,StringComparison.OrdinalIgnoreCase))
        {
            var requestedCount=Math.Clamp(queryContract?.RequestedCount??Math.Min(topCandidates.Length,5),1,topCandidates.Length);
            builder.Append("Within the ranked-candidate portion of the analysis, the locked POLOXI ordering is: ")
                .Append(string.Join(" ",topCandidates.Take(requestedCount).Select((candidate,index)=>$"{index+1}. {candidate.DisplayName} ({candidate.CompositeScore:P0})."))).AppendLine().AppendLine();
        }
        builder.Append("Confidence context: decision evidence confidence is ").Append((decisionConfidence??0m).ToString("P0"))
            .Append(", remaining uncertainty is ").Append(finalEntropy.NormalizedEntropy.ToString("P0"))
            .Append(", and decision-dimension coverage is ").Append(decisionEvidenceCoverage.ToString("P0")).Append('.');
        if(queryContract?.RequiresClarification==true&&!string.IsNullOrWhiteSpace(queryContract.ClarificationQuestion))
            builder.AppendLine().AppendLine().Append("Optional narrowing: ").Append(queryContract.ClarificationQuestion);
        return builder.ToString();
    }

    private static string BuildProcedureFullAnswer(string? llmAnswer,WideQueryContract queryContract,bool hasSafetyRisk)
    {
        var builder=new StringBuilder();
        if(hasSafetyRisk)
            builder.Append("Safety note: this request may involve real-world risk. Use qualified professionals or authoritative documentation before taking action.").AppendLine().AppendLine();
        builder.Append("POLOXI treated this as ").Append(queryContract.AnswerKind?.Replace('_',' ').ToLowerInvariant()??"a procedural answer");
        if(!string.IsNullOrWhiteSpace(queryContract.TargetObject))builder.Append(" for ").Append(queryContract.TargetObject);
        builder.Append('.').AppendLine().AppendLine();
        builder.Append(string.IsNullOrWhiteSpace(llmAnswer)?"No additional procedural prose was returned by the answer composer.":llmAnswer);
        return builder.ToString();
    }

    // V3.17 Deliverable Synthesis gate. Synthesis applies when the query is a compute/adjudicate
    // RESOLUTION task, when the ambiguity groups themselves are resolution deliverables, OR when a
    // non-ranking answer would otherwise fall back to bare interpretive prose (no ranked candidates
    // and no material ambiguity groups). True named-entity rankings keep their existing composer.
    private static bool ShouldSynthesizeDeliverable(WideConfiguration configuration,WideQueryContract? queryContract,IReadOnlyCollection<WideAmbiguityGroupDto> ambiguityGroups,WideCandidateDto[] topCandidates)
    {
        if(string.Equals(queryContract?.AnswerKind,AnswerKindResolution,StringComparison.OrdinalIgnoreCase))return true;
        var hasMaterialGroups=ambiguityGroups.Count>1;
        var isRanking=string.Equals(queryContract?.AnswerKind,AnswerKindEntityRanking,StringComparison.OrdinalIgnoreCase);
        if(hasMaterialGroups&&ambiguityGroups.Any(group=>IsResolutionLikeAmbiguityGroup(configuration,group)))return true;
        return !hasMaterialGroups&&topCandidates.Length==0&&!isRanking;
    }

    private static bool IsResolutionLikeAmbiguityGroup(WideConfiguration configuration,WideAmbiguityGroupDto group)
    {
        if(string.Equals(group.AnswerKindCode,AnswerKindResolution,StringComparison.OrdinalIgnoreCase))return true;
        if(string.Equals(group.CandidateKindCode,CandidateKindActionableSolution,StringComparison.OrdinalIgnoreCase))return true;
        if(FindAnswerKind(configuration,group.AnswerKindCode) is{RunsCandidateCompetition:false})return true;
        if(configuration.DeliverableSynthesisIndicators.Count==0)return false;
        var text=$"{group.GroupCode} {group.DisplayName} {group.Interpretation} {group.Summary}";
        return configuration.DeliverableSynthesisIndicators.Any(indicator=>ContainsConfiguredIndicator(text,indicator));
    }

    private static bool ContainsConfiguredIndicator(string text,string indicator)
    {
        if(string.IsNullOrWhiteSpace(text)||string.IsNullOrWhiteSpace(indicator))return false;
        var normalizedText=NormalizeIndicatorText(text);
        var normalizedIndicator=NormalizeIndicatorText(indicator);
        return normalizedIndicator.Length>0&&normalizedText.Contains(normalizedIndicator,StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeIndicatorText(string value)
    {
        var builder=new StringBuilder(value.Length);
        foreach(var character in value)
            builder.Append(char.IsLetterOrDigit(character)||character=='/'?char.ToLowerInvariant(character):' ');
        return System.Text.RegularExpressions.Regex.Replace(builder.ToString(),@"\s+"," ").Trim();
    }

    // Deterministic assembly of the resolution deliverable from pipeline state (no LLM call). The
    // determinacy verdict is driven by the query's declared output requirements vs. the grounded
    // evidence coverage and remaining uncertainty; blocking inputs are the output requirements the
    // run could not ground; citations reference the strongest enterprise and external evidence.
    private static WideResolutionDeliverableDto? BuildResolutionDeliverable(WideSearchRequest request,WideConfiguration configuration,WideQueryContract? queryContract,IReadOnlyCollection<WideAmbiguityGroupDto> ambiguityGroups,PoloxiEvidenceDto[] relevantEvidence,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,decimal? decisionConfidence,decimal decisionEvidenceCoverage,WideEntropyResult finalEntropy,WideCandidateDto[] topCandidates,IReadOnlyCollection<WideInterpretiveResultDto> interpretiveResults)
    {
        var confidence=Math.Clamp(decisionConfidence??0m,0m,1m);
        var coverage=Math.Clamp(decisionEvidenceCoverage,0m,1m);
        var uncertainty=Math.Clamp(finalEntropy.NormalizedEntropy,0m,1m);
        var hasEvidence=relevantEvidence.Length>0||externalKnowledge.Count>0;
        // Defect D (extended): "retrieved" is not the same as "admitted". A run can RETRIEVE external
        // authorities that the evidence-admission gate then rejects (e.g. legal snippets that name but do
        // not support the branch proposition), leaving decision coverage and confidence at 0 even though
        // hasEvidence is true. Admission is measured by what actually reached the decision, never by raw
        // retrieval counts, so the admission gate is preserved - not lowered.
        var hasAdmittedEvidence=coverage>0m||confidence>0m;
        var resolutionGroups=ambiguityGroups.Where(group=>IsResolutionLikeAmbiguityGroup(configuration,group)).OrderByDescending(group=>group.Confidence).ToArray();
        var hasResolutionAmbiguity=resolutionGroups.Length>1;
        // Defect D: a run can produce strong interpretive analysis (doctrine, reasoning, ranked items)
        // even when no external/enterprise evidence was admitted. Detect that so the deliverable can
        // preserve and surface the reasoning instead of collapsing to a blocked/null outcome.
        var groundedInterpretations=(interpretiveResults??[]).Where(result=>result is not null&&!string.IsNullOrWhiteSpace(result.Interpretation)).ToArray();
        var hasInterpretiveAnalysis=groundedInterpretations.Length>0;
        // Output requirements the run declared but could not ground become the blocking-input checklist.
        var outputRequirements=(queryContract?.OutputRequirements??[]).Where(item=>!string.IsNullOrWhiteSpace(item)).Select(item=>item.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var ambiguousInputs=(queryContract?.AmbiguousConcepts??[]).Concat(queryContract?.AmbiguousTerms??[]).Where(item=>!string.IsNullOrWhiteSpace(item)).Select(item=>item.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var blockingInputs=new List<string>();
        // When no evidence was ADMITTED but interpretive analysis exists, qualify (do not block): the
        // analysis stands on model reasoning and must be flagged as unverified rather than discarded.
        if(!hasAdmittedEvidence&&!hasInterpretiveAnalysis)blockingInputs.Add("No grounded facts or rules were retrieved for the supplied inputs; the outcome cannot be computed from the material provided.");
        else if(!hasAdmittedEvidence&&hasInterpretiveAnalysis)blockingInputs.Add(hasEvidence?"The analysis below is derived from model reasoning; the retrieved sources were not admitted as supporting evidence, so verify against authoritative sources before relying on it.":"The analysis below is derived from model reasoning without admitted external or enterprise evidence; verify against authoritative sources before relying on it.");
        if(hasResolutionAmbiguity)blockingInputs.Add($"Resolve the requested deliverable meaning: {string.Join(" or ",resolutionGroups.Take(4).Select(group=>group.DisplayName))}.");
        blockingInputs.AddRange(ambiguousInputs.Select(item=>$"Unresolved input: {item}"));
        // Output/presentation requirements (headings, brevity, structure) are NOT deciding facts, so they
        // must never be reported as "missing grounding" when the interpretive analysis already delivers the
        // substantive content. Only surface them as blocking when the analysis itself is absent.
        if(outputRequirements.Length>0&&coverage<0.5m&&!hasInterpretiveAnalysis)
            blockingInputs.AddRange(outputRequirements.Select(item=>$"Insufficient grounding for required output: {item}"));
        var target=BuildResolutionTarget(queryContract,resolutionGroups);
        // Determinacy: RESOLVED needs admitted evidence, adequate coverage, and low residual uncertainty.
        // UNVERIFIED preserves interpretive analysis produced without ADMITTED evidence (defect D): the
        // reasoning is delivered, but the run is explicitly marked as not evidence-grounded. This covers
        // both "nothing retrieved" and "retrieved but rejected by the admission gate" so a fully-analyzed
        // run is never demoted to BLOCKED - the deliverable is never inferior to the interpretive analysis.
        string determinacy;
        if(hasAdmittedEvidence&&coverage>=0.5m&&uncertainty<=0.5m&&blockingInputs.Count==0)determinacy="RESOLVED";
        else if(hasAdmittedEvidence)determinacy="PARTIAL";
        else if(hasInterpretiveAnalysis)determinacy="UNVERIFIED";
        else determinacy="BLOCKED";
        var citations=BuildResolutionCitations(relevantEvidence,externalKnowledge);
        var reason=BuildResolutionReason(determinacy,target,relevantEvidence,externalKnowledge,coverage,confidence,uncertainty,groundedInterpretations);
        var headline=determinacy switch
        {
            "RESOLVED"=>$"POLOXI resolved {target} from grounded evidence.",
            "PARTIAL"=>hasResolutionAmbiguity?$"POLOXI partially resolved {target}; multiple deliverable meanings remain possible.":$"POLOXI partially resolved {target}; some required inputs are still unresolved.",
            "UNVERIFIED"=>$"POLOXI analyzed {target} from reasoning, but the conclusion is unverified — no external or enterprise evidence was admitted.",
            _=>$"POLOXI cannot resolve {target} yet — required inputs are missing."
        };
        // Defect D: for UNVERIFIED runs, carry the strongest interpretive analysis forward as the outcome
        // so the substantive reasoning survives instead of the outcome collapsing to null.
        var outcome=determinacy switch
        {
            "BLOCKED"=>null,
            "UNVERIFIED"=>BuildResolutionOutcome(target,relevantEvidence,externalKnowledge,topCandidates)??BuildInterpretiveOutcome(groundedInterpretations),
            _=>BuildResolutionOutcome(target,relevantEvidence,externalKnowledge,topCandidates)
        };
        return new(determinacy,headline,outcome,reason,blockingInputs,citations,confidence,coverage,uncertainty);
    }

    // Defect D: compose an outcome string from the strongest interpretive result when no evidence-backed
    // outcome exists, so reasoning-only runs still deliver their substantive analysis.
    private static string? BuildInterpretiveOutcome(WideInterpretiveResultDto[] interpretiveResults)
    {
        var strongest=interpretiveResults.OrderByDescending(result=>result.Confidence).FirstOrDefault();
        if(strongest is null)return null;
        var label=string.IsNullOrWhiteSpace(strongest.BranchDisplayName)?strongest.Interpretation.Trim():strongest.BranchDisplayName.Trim();
        var detail=TrimDescription(strongest.Interpretation);
        return string.IsNullOrWhiteSpace(detail)||string.Equals(label,detail,StringComparison.OrdinalIgnoreCase)?label:$"{label} — {detail}";
    }

    private static string BuildResolutionTarget(WideQueryContract? queryContract,IReadOnlyCollection<WideAmbiguityGroupDto> resolutionGroups)
    {
        if(resolutionGroups.Count>1)
        {
            var leading=resolutionGroups.OrderByDescending(group=>group.Confidence).First();
            return $"the requested resolution, led by {leading.DisplayName}";
        }
        if(resolutionGroups.Count==1)return resolutionGroups.First().DisplayName;
        return string.IsNullOrWhiteSpace(queryContract?.TargetObject)?"the requested outcome":queryContract!.TargetObject!.Trim();
    }

    private static IReadOnlyCollection<WideResolutionCitationDto> BuildResolutionCitations(PoloxiEvidenceDto[] relevantEvidence,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge)
    {
        var citations=new List<WideResolutionCitationDto>();
        foreach(var item in relevantEvidence.OrderByDescending(e=>e.RelevanceScore).Take(5))
            citations.Add(new("ENTERPRISE",item.Title,TrimDescription(item.Excerpt),item.NavigationRoute));
        foreach(var item in externalKnowledge.OrderByDescending(e=>e.Score).Take(5))
            citations.Add(new("EXTERNAL",item.Title,TrimDescription(item.Snippet),item.Url));
        return citations;
    }

    private static string BuildResolutionReason(string determinacy,string target,PoloxiEvidenceDto[] relevantEvidence,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,decimal coverage,decimal confidence,decimal uncertainty,WideInterpretiveResultDto[] interpretiveResults)
    {
        var builder=new StringBuilder();
        var enterpriseCount=relevantEvidence.Length;
        var externalCount=externalKnowledge.Count;
        if(determinacy=="BLOCKED")
        {
            builder.Append("The supplied facts and rules were not sufficient to compute ").Append(target)
                .Append(". POLOXI grounded ").Append(enterpriseCount).Append(" enterprise and ").Append(externalCount)
                .Append(" external evidence items, but the deciding inputs remain missing or unresolved. Provide the blocking inputs below to complete the determination.");
            return builder.ToString();
        }
        if(determinacy=="UNVERIFIED")
        {
            var strongestInterpretation=interpretiveResults.OrderByDescending(result=>result.Confidence).FirstOrDefault();
            builder.Append("Reasoned analysis for ").Append(target).Append(": ");
            if(strongestInterpretation is not null&&!string.IsNullOrWhiteSpace(strongestInterpretation.BranchDisplayName))builder.Append("led by the \"").Append(strongestInterpretation.BranchDisplayName.Trim()).Append("\" interpretation");
            else builder.Append("derived from the interpretive analysis");
            if(externalCount>0||enterpriseCount>0)
                builder.Append(". POLOXI retrieved ").Append(enterpriseCount).Append(" enterprise and ").Append(externalCount)
                    .Append(" external source(s), but none were admitted as supporting evidence for the deciding propositions, so this conclusion rests on model reasoning at ");
            else
                builder.Append(". No external or enterprise evidence was admitted (0 grounded items), so this conclusion rests on model reasoning at ");
            builder.Append(confidence.ToString("P0")).Append(" decision confidence with ").Append(uncertainty.ToString("P0"))
                .Append(" residual uncertainty. Treat it as unverified and confirm against authoritative sources before relying on it.");
            return builder.ToString();
        }
        var strongest=relevantEvidence.OrderByDescending(e=>e.RelevanceScore).FirstOrDefault();
        builder.Append("Best-supported determination for ").Append(target).Append(": ");
        if(strongest is not null)builder.Append("primarily supported by \"").Append(strongest.Title).Append("\"");
        else if(externalKnowledge.Count>0)builder.Append("primarily supported by \"").Append(externalKnowledge.OrderByDescending(e=>e.Score).First().Title).Append("\"");
        else builder.Append("supported by the grounded analysis");
        builder.Append(" (decision-evidence coverage ").Append(coverage.ToString("P0")).Append(", decision confidence ").Append(confidence.ToString("P0")).Append(", residual uncertainty ").Append(uncertainty.ToString("P0")).Append(").");
        if(determinacy=="PARTIAL")builder.Append(" This is a partial resolution: resolve the blocking inputs below to reach a fully determinate outcome.");
        return builder.ToString();
    }

    private static string? BuildResolutionOutcome(string target,PoloxiEvidenceDto[] relevantEvidence,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,WideCandidateDto[] topCandidates)
    {
        // POLOXI enforces: when the Candidate x Branch competition produced a winner, the deliverable
        // Outcome MUST be the authoritative ranking winner (topCandidates[0]). Evidence is disclosed as
        // support in the Reason/Citations only - it must never independently name a different candidate,
        // which previously happened on near-ties (winner vs strongest-evidence excerpt divergence).
        var winner=topCandidates.OrderBy(c=>c.RankNumber).FirstOrDefault();
        if(winner is not null&&!string.IsNullOrWhiteSpace(winner.DisplayName))
            return string.IsNullOrWhiteSpace(winner.Detail)?winner.DisplayName.Trim():$"{winner.DisplayName.Trim()} - {winner.Detail!.Trim()}";
        var strongest=relevantEvidence.OrderByDescending(e=>e.RelevanceScore).FirstOrDefault();
        if(strongest is not null&&!string.IsNullOrWhiteSpace(strongest.Excerpt))return TrimDescription(strongest.Excerpt);
        var external=externalKnowledge.OrderByDescending(e=>e.Score).FirstOrDefault();
        if(external is not null&&!string.IsNullOrWhiteSpace(external.Snippet))return TrimDescription(external.Snippet);
        return null;
    }

    // Fold the structured deliverable into the human-ready prose answer so the primary text response
    // leads with the determination, reason, and any blocking inputs before the pipeline's own prose.
    private static string BuildResolutionFullAnswer(WideResolutionDeliverableDto deliverable,string? existingAnswer)
    {
        var builder=new StringBuilder();
        builder.Append("Deliverable Synthesis").AppendLine().AppendLine();
        builder.Append(deliverable.Headline).AppendLine().AppendLine();

        // Bottom line up front: the determination, framed in plain enterprise language with an
        // explicit confidence posture so the reader knows how firm the outcome is before the detail.
        var determinacyFraming=deliverable.DeterminacyCode switch
        {
            "RESOLVED"=>"This is a determinate outcome:",
            "PARTIAL"=>"This is a partial determination — directionally supported but not yet fully settled:",
            "BLOCKED"=>"This outcome could not be fully determined from the available inputs:",
            "UNVERIFIED"=>"This outcome rests on model reasoning and is not yet evidence-verified:",
            _=>"Determination:"
        };
        var confidencePosture=deliverable.Confidence>=.75m?"high confidence":deliverable.Confidence>=.5m?"moderate confidence":"low confidence";
        if(!string.IsNullOrWhiteSpace(deliverable.Outcome))
            builder.Append("Bottom line: ").Append(determinacyFraming).Append(' ').Append(deliverable.Outcome)
                .Append(" POLOXI holds this at ").Append(confidencePosture).Append(" (")
                .Append(deliverable.Confidence.ToString("P0")).Append(" decision confidence, ")
                .Append(deliverable.EvidenceCoverage.ToString("P0")).Append(" evidence coverage, ")
                .Append(deliverable.RemainingUncertainty.ToString("P0")).Append(" residual uncertainty).")
                .AppendLine().AppendLine();

        builder.Append("Rationale").AppendLine();
        builder.Append(deliverable.Reason).AppendLine();

        if(deliverable.DecisiveConditions.Count>0)
        {
            builder.AppendLine().Append("Decisive conditions (what drove the outcome):").AppendLine();
            foreach(var condition in deliverable.DecisiveConditions)
                builder.Append("- ").Append(condition.Description).Append(" (support ").Append(condition.Support.ToString("P0")).Append(", ").Append(condition.SourceCode=="EVIDENCE"?"grounded in retrieved evidence":condition.SourceCode=="INTERPRETIVE"?"supported by model reasoning":"unresolved — needs confirmation").Append(").").AppendLine();
        }

        if(deliverable.BlockingInputs.Count>0)
        {
            builder.AppendLine().Append("Required to fully resolve (close these to reach a determinate outcome):").AppendLine();
            foreach(var item in deliverable.BlockingInputs)builder.Append("- ").Append(item).AppendLine();
        }

        if(deliverable.Citations.Count>0)
        {
            builder.AppendLine().Append("Supporting evidence (what each source contributes):").AppendLine();
            foreach(var citation in deliverable.Citations)
            {
                builder.Append("- [").Append(citation.SourceCode=="EXTERNAL"?"Web":"Enterprise").Append("] ").Append(citation.Title);
                // Surface the substantive excerpt, not just the title, so the reader can see WHY the
                // source supports the determination without leaving the answer.
                if(!string.IsNullOrWhiteSpace(citation.Detail))builder.Append(" — ").Append(TrimDescription(citation.Detail));
                builder.AppendLine();
            }
        }

        // Interpretive takeaway: translate the determinacy + confidence posture into an action-oriented
        // recommendation an enterprise reader can act on, instead of ending on raw metrics.
        builder.AppendLine().Append("What this means: ");
        builder.Append(deliverable.DeterminacyCode switch
        {
            "RESOLVED"=>"the determination is well supported and can be relied on for this request; the supporting evidence above corroborates the outcome.",
            "PARTIAL"=>"the leading outcome is directionally sound but sensitive to the open inputs listed above — resolve those before treating it as final.",
            "BLOCKED"=>"the deciding inputs are missing, so no outcome should be relied on until the required inputs above are supplied.",
            "UNVERIFIED"=>"the outcome is a reasoned estimate only — confirm it against authoritative sources before relying on it.",
            _=>"review the supporting evidence and open inputs above before acting on this outcome."
        }).AppendLine();

        if(!string.IsNullOrWhiteSpace(existingAnswer)&&!string.Equals(existingAnswer,"POLOXI completed the analysis, but no final prose was returned by the answer composer.",StringComparison.Ordinal))
            builder.AppendLine().Append("Analysis detail:").AppendLine().Append(existingAnswer);
        return builder.ToString();
    }

    // V3.18 Resolution Deepening (R+1 Decisive Sub-Resolution). Bounded, RESOLUTION-only, single-depth,
    // deterministic (no extra LLM call). When enabled it runs for EVERY substantive RESOLUTION and
    // *challenges* the resolution - it does not wait for the resolution to recognize its own weakness,
    // which is exactly where a hidden failure would otherwise escape. It answers "what outcome-changing
    // discriminators would have to be true for each surviving candidate to win?" using data the pipeline
    // already computed (candidate branch scores and interpretive confidence), then feeds those into the
    // existing Candidate x Branch competition. It NEVER changes the winner, ranking, or confidence - it
    // only surfaces which discriminators decide the outcome. Empty result = nothing material to surface
    // (e.g. a cleanly-separated resolution with no alternative discriminator); caller leaves state as-is.
    private static IReadOnlyCollection<WideResolutionConditionDto> BuildResolutionDeepening(WideConfiguration configuration,WideResolutionDeliverableDto deliverable,WideCandidateDto[] topCandidates,IReadOnlyCollection<WideInterpretiveResultDto> interpretiveResults,decimal decisionEvidenceCoverage)
    {
        // Decompose the decisive discriminators the surviving proposition still bundles. Candidate branch
        // dimensions are the outcome-changing conditions; interpretive branches back them. No trigger
        // gate: the pass runs for every substantive RESOLUTION so it can expose distinctions the
        // resolution collapsed. Simple cases naturally fall out below the minimum and cost nothing.
        var conditions=new List<WideResolutionConditionDto>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var winner=topCandidates.Length>0?topCandidates[0]:null;
        if(winner is not null)
        {
            foreach(var score in winner.BranchScores.OrderByDescending(s=>s.EvidenceScore))
            {
                if(string.IsNullOrWhiteSpace(score.BranchDisplayName)||!seen.Add(score.BranchDisplayName))continue;
                var support=Math.Clamp(score.EvidenceScore,0m,1m);
                var source=support>0m?"EVIDENCE":"UNRESOLVED";
                conditions.Add(new($"COND_{conditions.Count+1}",score.BranchDisplayName.Trim(),support,source));
            }
        }
        foreach(var interpretive in (interpretiveResults??[]).Where(r=>r is not null&&!string.IsNullOrWhiteSpace(r.BranchDisplayName)).OrderByDescending(r=>r.Confidence))
        {
            if(!seen.Add(interpretive.BranchDisplayName))continue;
            conditions.Add(new($"COND_{conditions.Count+1}",interpretive.BranchDisplayName.Trim(),Math.Clamp(interpretive.Confidence,0m,1m),"INTERPRETIVE"));
        }
        // Below the minimum there is no material distinction to surface (the resolution really was
        // single-mechanism); above the maximum, cap to protect latency and avoid branch explosion.
        if(conditions.Count<configuration.ResolutionDeepeningMinConditions)return [];
        return conditions
            .OrderByDescending(condition=>condition.Support)
            .Take(configuration.ResolutionDeepeningMaxConditions)
            .Select((condition,index)=>condition with{ConditionCode=$"COND_{index+1}"})
            .ToArray();
    }

    private static string ValidateWinnerBoundFinalAnswer(string answerText,WideCandidateDto[] topCandidates,WideQueryContract? queryContract,WideEntropyResult finalEntropy,decimal? decisionConfidence,decimal? winnerStability,decimal? topKStability,decimal decisionEvidenceCoverage,IReadOnlyCollection<WideBranchRecord>? hierarchy=null)
    {
        if(topCandidates.Length==0||string.IsNullOrWhiteSpace(answerText))return answerText;
        var winner=topCandidates[0].DisplayName;
        if(!answerText.Contains(winner,StringComparison.OrdinalIgnoreCase))
            return BuildWinnerBoundFinalAnswer(topCandidates,queryContract,finalEntropy,decisionConfidence,winnerStability,topKStability,decisionEvidenceCoverage,hierarchy);
        foreach(var nonWinner in topCandidates.Skip(1))
        {
            if(ContainsNonWinnerRecommendation(answerText,nonWinner.DisplayName))
                return BuildWinnerBoundFinalAnswer(topCandidates,queryContract,finalEntropy,decisionConfidence,winnerStability,topKStability,decisionEvidenceCoverage,hierarchy);
        }
        return answerText;
    }

    private static bool ContainsNonWinnerRecommendation(string text,string candidateName)
    {
        if(string.IsNullOrWhiteSpace(candidateName)||!text.Contains(candidateName,StringComparison.OrdinalIgnoreCase))return false;
        var escaped=System.Text.RegularExpressions.Regex.Escape(candidateName);
        return System.Text.RegularExpressions.Regex.IsMatch(text,$@"\b(select|choose|pick|recommend|recommended|conclude|concludes|winner|best|ranks?\s+#?1|ranked\s+first)\b[^.\n]{{0,160}}{escaped}|{escaped}[^.\n]{{0,160}}\b(is\s+the\s+winner|is\s+best|ranks?\s+#?1|ranked\s+first|should\s+be\s+selected|should\s+be\s+chosen|best\s+fits|best\s+aligns)\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    private static WideAnswerContext? ComposeAnswerContext(string answerStatus,WideCandidateDto[] topCandidates,WideQueryContract? queryContract,decimal? decisionConfidence,decimal? winnerStability,decimal decisionEvidenceCoverage,bool isIntentGap,IReadOnlyCollection<WideCandidateInsight>? candidateInsights=null,WideOutputContractResultDto? outputContract=null,IReadOnlyCollection<WideBranchRecord>? hierarchy=null)
    {
        if(topCandidates.Length==0)return queryContract is null?null:new(WideResponseModes.Answer,"Moderate",BuildNonRankingConfidenceNarrative(queryContract))
        {
            AnswerKindCode=queryContract.AnswerKind,
            CandidateKindCode=queryContract.CandidateKind,
            OutputShape=queryContract.OutputShape,
            TargetObject=queryContract.TargetObject??queryContract.EntityType,
            PresentationGuidance=BuildPresentationGuidance(queryContract)
        };
        // Response mode routes the UX: intent gap → candidate choice; weak grounding → evidence
        // warning; close ranking → ranking + optional preference; decisive winner → direct answer.
        var margin=topCandidates.Length<2?1m:Math.Clamp((topCandidates[0].CompositeScore-topCandidates[1].CompositeScore)/Math.Max(topCandidates[0].CompositeScore,.0001m),0,1);
        var responseMode=answerStatus=="USER_CLARIFICATION_REQUIRED"?WideResponseModes.ClarificationRequired
            :decisionEvidenceCoverage<.35m?WideResponseModes.LimitedEvidence
            :topCandidates.Length>1&&(margin<.15m||(winnerStability??1m)<.75m)?WideResponseModes.AnswerWithRefinement
            :WideResponseModes.Answer;
        // Human confidence: translate the metric bundle into language an ordinary user understands.
        var confidence=decisionConfidence??0m;
        var confidenceLabel=confidence>=.75m?"High":confidence>=.5m?"Moderate":"Low";
        var winner=topCandidates[0];
        var confidenceNarrative=responseMode switch
        {
            WideResponseModes.ClarificationRequired=>"Several distinct matches are possible — one detail from you resolves which one is meant.",
            WideResponseModes.LimitedEvidence=>$"{winner.DisplayName} is the current front-runner in this analysis. It makes a strong directional call while more of the deciding factors are still being corroborated with retrieved evidence.",
            WideResponseModes.AnswerWithRefinement=>$"{winner.DisplayName} leads this analysis, but several candidates scored closely and the ranking could change depending on how the deciding factors are weighted.",
            _=>$"{winner.DisplayName} leads this analysis with clear separation from the alternatives.",
        };
        // Winner strengths and weaknesses: the candidate's best and worst decision dimensions.
        // V2.9.5: dimensions are DEDUPLICATED by humanized name and a dimension can never appear in
        // both lists (with few dimensions, top-3 and bottom-2 windows can overlap — "Quality of Life"
        // must not render as a strength and a weakness simultaneously). Names are humanized here so
        // the presentation layer never shows raw "Best by X" branch labels in winner explanations.
        var winnerScores=CompressReasonScores(winner.BranchScores,hierarchy).ToArray();
        var strengths=winnerScores.Where(score=>score.Score>.05m).Take(3).ToArray();
        var strengthNames=strengths.Select(score=>score.DimensionName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var weaknesses=winnerScores.Reverse().Take(2)
            .Where(score=>!strengthNames.Contains(score.DimensionName)&&score.Score<winnerScores[0].Score)
            .ToArray();
        // Ranking-card summaries: each candidate's best dimension and its weakest (main trade-off),
        // with their evidence scores and human-friendly dimension names ("Best by Quality of Life"
        // → "Quality of Life"). The trade-off is only surfaced when it is meaningfully weaker than
        // the best dimension — a flat profile has no honest trade-off to report.
        var summaries=topCandidates.Take(10).Select(candidate=>
        {
            var ordered=CompressReasonScores(candidate.BranchScores,hierarchy).ToArray();
            var best=ordered.Length>0?ordered[0]:null;
            var worst=ordered.Length>1?ordered[^1]:null;
            var hasTradeOff=best is not null&&worst is not null&&best.Score-worst.Score>=.05m;
            // V2.9.1: grounded human-facing themes (from the answer LLM, constrained to supplied
            // evidence) take presentation priority over raw dimension chips; the dimension data is
            // kept as fallback and tooltip context. Matching is by candidate name, tolerant of the
            // LLM using a shorter or longer form of the same entity name.
            var insight=candidateInsights?.FirstOrDefault(item=>!string.IsNullOrWhiteSpace(item.CandidateName)
                &&(string.Equals(item.CandidateName.Trim(),candidate.DisplayName.Trim(),StringComparison.OrdinalIgnoreCase)
                ||candidate.DisplayName.Contains(item.CandidateName.Trim(),StringComparison.OrdinalIgnoreCase)
                ||item.CandidateName.Contains(candidate.DisplayName.Trim(),StringComparison.OrdinalIgnoreCase)));
            return new WideCandidateSummaryDto(candidate.DisplayName,candidate.CompositeScore,
                best?.DimensionName,
                hasTradeOff?worst!.DimensionName:null)
            {BestForScore=best?.Score,TradeOffScore=hasTradeOff?worst!.Score:null,
             BestFor=string.IsNullOrWhiteSpace(insight?.BestFor)?null:insight!.BestFor!.Trim(),
             PraisedFor=insight?.PraisedFor?.Where(theme=>!string.IsNullOrWhiteSpace(theme)).Select(theme=>theme.Trim()).Take(4).ToArray()??[],
             WatchOutFor=insight?.WatchOutFor?.Where(theme=>!string.IsNullOrWhiteSpace(theme)).Select(theme=>theme.Trim()).Take(4).ToArray()??[],
             SupportTierCode=candidate.SupportTierCode};
        }).ToArray();
        // Winner-vs-alternative contrasts: dimensions each side leads on, from the same score matrix.
        var contrasts=topCandidates.Skip(1).Take(3).Select(alternative=>
        {
            var winnerLeads=new List<string>();var alternativeLeads=new List<string>();
            var winnerMap=CompressReasonScoreMap(winner.BranchScores,hierarchy);
            var alternativeMap=CompressReasonScoreMap(alternative.BranchScores,hierarchy);
            foreach(var winnerScore in winnerMap)
            {
                if(!alternativeMap.TryGetValue(winnerScore.Key,out var alternativeScore))continue;
                if(winnerScore.Value>alternativeScore+.02m)winnerLeads.Add(winnerScore.Key);
                else if(alternativeScore>winnerScore.Value+.02m)alternativeLeads.Add(winnerScore.Key);
            }
            return new WideCandidateContrastDto(alternative.DisplayName,alternative.CompositeScore,winnerLeads,alternativeLeads);
        }).ToArray();
        // Changeable dimensions: highest cross-candidate separation — reweighting these could flip
        // the ranking, so they become the personalization/"could change if" chips. Intent-gap runs
        // skip this: personalization applies to decision uncertainty, not identity ambiguity.
        var changeable=isIntentGap?[]:topCandidates.Take(4)
            .SelectMany(candidate=>CompressReasonScores(candidate.BranchScores,hierarchy))
            .GroupBy(score=>score.DimensionName,StringComparer.OrdinalIgnoreCase)
            .Where(group=>group.Count()>1)
            .Select(group=>(Dimension:group.Key,Separation:group.Max(score=>score.Score)-group.Min(score=>score.Score)))
            .Where(item=>item.Separation>=.05m)
            .OrderByDescending(item=>item.Separation)
            .Take(5)
            .Select(item=>item.Dimension)
            .ToArray();
        // V2.9.2 Single Ranking-Changing Uncertainty: identify the ONE unresolved dimension most
        // likely to change #1 and the candidate most likely to replace it. Deterministic, zero-LLM:
        // for each non-violating challenger, the driving dimension is where the challenger most
        // out-scores the winner; the challenger with the smallest composite gap AND at least one
        // dimension advantage is the likely replacement. Only surfaced when the decision is not
        // decisive (thin margin, low confidence, or unstable winner) and not an intent gap.
        WideRankingChangeDriverDto? rankingChangeDriver=null;
        var rankingUnsettled=margin<.15m||(decisionConfidence??1m)<.75m||(winnerStability??1m)<.75m;
        if(!isIntentGap&&rankingUnsettled&&topCandidates.Length>1)
        {
            foreach(var challenger in topCandidates.Skip(1).Take(3))
            {
                var winnerMap=CompressReasonScoreMap(winner.BranchScores,hierarchy);
                var bestAdvantage=CompressReasonScores(challenger.BranchScores,hierarchy)
                    .Where(challengerScore=>winnerMap.ContainsKey(challengerScore.DimensionName))
                    .Select(challengerScore=>(ChallengerScore:challengerScore,WinnerScore:winnerMap[challengerScore.DimensionName],Advantage:challengerScore.Score-winnerMap[challengerScore.DimensionName]))
                    .OrderByDescending(pair=>pair.Advantage)
                    .FirstOrDefault();
                if(bestAdvantage.ChallengerScore is null||bestAdvantage.Advantage<=0)continue;
                rankingChangeDriver=new(bestAdvantage.ChallengerScore.DimensionName,challenger.DisplayName,Math.Clamp(winner.CompositeScore-challenger.CompositeScore,0,1))
                {WinnerScore=bestAdvantage.WinnerScore,ChallengerScore=bestAdvantage.ChallengerScore.Score};
                break;
            }
        }
        return new(responseMode,confidenceLabel,confidenceNarrative)
        {
            AnswerKindCode=queryContract?.AnswerKind,
            CandidateKindCode=queryContract?.CandidateKind,
            OutputShape=queryContract?.OutputShape,
            TargetObject=queryContract?.TargetObject??queryContract?.EntityType,
            PresentationGuidance=queryContract is null?[]:BuildPresentationGuidance(queryContract),
            WinnerDisplayName=responseMode==WideResponseModes.ClarificationRequired?null:winner.DisplayName,
            WinnerStrengths=strengths,WinnerWeaknesses=weaknesses,
            CandidateSummaries=summaries,CandidateContrasts=contrasts,ChangeableDimensions=changeable,
            OutputContract=outputContract,RankingChangeDriver=rankingChangeDriver,
        };
    }

    private static string BuildNonRankingConfidenceNarrative(WideQueryContract queryContract)=>queryContract.AnswerKind switch
    {
        AnswerKindClarificationRequired=>"The query has materially different meanings, so POLOXI needs clarification before evidence execution.",
        AnswerKindDiagnosticProcedure=>"POLOXI produced a diagnostic or procedural answer rather than a candidate ranking.",
        AnswerKindTechnicalRecommendation=>"POLOXI produced a technical recommendation using the fixed query contract instead of a named-entity competition.",
        AnswerKindContentEnumeration=>"POLOXI enumerated content matching the fixed query contract rather than selecting a winner.",
        _=>"POLOXI answered using the fixed query contract without a candidate competition."
    };

    private static IReadOnlyCollection<string> BuildPresentationGuidance(WideQueryContract queryContract)
    {
        var guidance=new List<string>();
        if(!string.IsNullOrWhiteSpace(queryContract.OutputShape))guidance.Add($"Render as {queryContract.OutputShape}.");
        switch(queryContract.AnswerKind)
        {
            case AnswerKindEntityRanking:
                guidance.Add(queryContract.RequestedCount is >0?$"Show exactly up to {queryContract.RequestedCount} ranked, non-violating candidates when enough evidence-backed candidates exist.":"Show an evidence-weighted ranked list.");
                break;
            case AnswerKindDiagnosticProcedure:
                guidance.Add("Show ordered diagnostic or troubleshooting steps, not competing entity cards.");
                break;
            case AnswerKindTechnicalRecommendation:
                guidance.Add("Show recommended actions with rationale, prerequisites, risks, and trade-offs.");
                break;
            case AnswerKindContentEnumeration:
                guidance.Add("Show a grouped enumeration and avoid declaring a single winner unless the user asked for one.");
                break;
            case AnswerKindClarificationRequired:
                guidance.Add("Show the clarification question and options before deeper execution.");
                break;
            default:
                guidance.Add("Render a direct answer while preserving stated constraints.");
                break;
        }
        if(queryContract.RequiredTerms.Count>0)guidance.Add($"Preserve required terms: {string.Join("; ",queryContract.RequiredTerms)}.");
        if(queryContract.ExcludedTerms.Count>0)guidance.Add($"Exclude terms: {string.Join("; ",queryContract.ExcludedTerms)}.");
        if(queryContract.SafetyRiskCode is "MEDIUM" or "HIGH")guidance.Add("Include safety-aware caveats and avoid unsafe operational instructions.");
        return guidance.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // V2.8.6 post-competition identity dedup: two ranked candidates whose CORE tokens are identical
    // ("Overland Park, Kansas" / "Overland Park") are one entity and must hold one ranking position.
    // The stronger instance (better rank; richer name on ties) survives; scores are never altered.
    // V3.3.1 qualifier-echo merge: the comma strip in CanonicalTokens loses the qualifier tokens, so
    // "White Beach, Boracay Island" ([White, Beach]) and "Boracay" ([Boracay]) never key-match even
    // though the LLM echoed one entity twice. Bare containment would be WRONG ("Palawan" is not
    // "Nacpan Beach, Palawan"), so the merge additionally requires an IDENTICAL detail payload —
    // the LLM describing two rows with the exact same text is deterministic evidence of an echo,
    // while genuinely distinct places always describe differently.
    private static IReadOnlyCollection<WideCandidateDto> DeduplicateCandidatesByCanonicalTokens(IReadOnlyCollection<WideCandidateDto> candidates,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge)
    {
        var survivors=new List<WideCandidateDto>();
        var seen=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach(var candidate in candidates.OrderBy(candidate=>candidate.IsConstraintViolation).ThenBy(candidate=>candidate.RankNumber))
        {
            var key=string.Join(' ',CanonicalTokens(candidate.DisplayName));
            if(key.Length==0)key=candidate.DisplayName.Trim();
            if(seen.TryGetValue(key,out var existingIndex))
            {
                // Same entity: keep the earlier (better-ranked) instance but prefer the richer name form.
                if(candidate.DisplayName.Length>survivors[existingIndex].DisplayName.Length)
                    survivors[existingIndex]=survivors[existingIndex] with{DisplayName=candidate.DisplayName,Detail=survivors[existingIndex].Detail??candidate.Detail};
                continue;
            }
            var echoIndex=survivors.FindIndex(existing=>IsQualifierEcho(existing,candidate));
            if(echoIndex>=0)
            {
                if(candidate.DisplayName.Length>survivors[echoIndex].DisplayName.Length)
                    survivors[echoIndex]=survivors[echoIndex] with{DisplayName=candidate.DisplayName,Detail=survivors[echoIndex].Detail??candidate.Detail};
                continue;
            }
            // V3.4.3 subset-alias merge: within ONE ranked competition, a candidate whose significant
            // tokens are a subset of another ranked candidate's is the same entity echoed under a
            // shorter/partial name ("University of the Philippines" vs "University of the Philippines
            // Diliman", "Santo Tomas" vs "University of Santo Tomas", "Manila University" vs "Ateneo de
            // Manila University"). Connective tokens (of/the/de/la...) never count as distinguishing.
            // Guardrail: the shorter side must have >=2 significant tokens - single-token names
            // ("Manila", "Palawan") are legitimate standalone entities and are never subset-merged.
            // The better-ranked instance keeps the position; scores are never altered.
            // V3.6.1 guardrail: a subset name independently attested by the evidence (mentioned in a
            // snippet with all occurrences of the longer form removed) is a DISTINCT sibling entity
            // ("Rolling Hills" vs "Rolling Hills Estates") and is never subset-merged.
            var subsetIndex=survivors.FindIndex(existing=>!existing.IsConstraintViolation&&!candidate.IsConstraintViolation
                &&IsSubsetAlias(existing.DisplayName,candidate.DisplayName)
                &&!SubsetNameIndependentlyAttested(existing.DisplayName,candidate.DisplayName,externalKnowledge));
            if(subsetIndex>=0)
            {
                if(candidate.DisplayName.Length>survivors[subsetIndex].DisplayName.Length)
                    survivors[subsetIndex]=survivors[subsetIndex] with{DisplayName=candidate.DisplayName,Detail=survivors[subsetIndex].Detail??candidate.Detail};
                continue;
            }
            seen[key]=survivors.Count;
            survivors.Add(candidate);
        }
        return survivors.Select((candidate,index)=>candidate with{RankNumber=index+1}).ToArray();
    }

    // V3.3.1: full-name tokens (qualifiers INCLUDED, noise suffixes removed) — the containment side
    // of the qualifier-echo test. CanonicalTokens intentionally strips qualifiers for keying; this
    // variant keeps them so "Boracay" can be found inside "White Beach, Boracay Island".
    private static string[] FullNameTokens(string name)=>
        name.Split([' ',',','(',')','-','—','/'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Where(token=>!CanonicalNoiseSuffixes.Contains(token,StringComparer.OrdinalIgnoreCase))
            .ToArray();

    private static bool IsQualifierEcho(WideCandidateDto first,WideCandidateDto second)
    {
        // Identical detail payload is mandatory: containment alone falsely merges a region into a
        // place within it. Blank details carry no echo evidence — never merge on them.
        if(string.IsNullOrWhiteSpace(first.Detail)||string.IsNullOrWhiteSpace(second.Detail))return false;
        if(!string.Equals(first.Detail.Trim(),second.Detail.Trim(),StringComparison.OrdinalIgnoreCase))return false;
        var firstTokens=FullNameTokens(first.DisplayName);
        var secondTokens=FullNameTokens(second.DisplayName);
        if(firstTokens.Length==0||secondTokens.Length==0)return false;
        var(shorter,longer)=firstTokens.Length<=secondTokens.Length?(firstTokens,secondTokens):(secondTokens,firstTokens);
        return shorter.All(token=>longer.Contains(token,StringComparer.OrdinalIgnoreCase));
    }

    // V3.4.3: connective/filler tokens that never distinguish one institution/place from another.
    private static readonly HashSet<string> SubsetConnectiveTokens=new(StringComparer.OrdinalIgnoreCase)
    {
        "of","the","de","del","della","la","le","los","las","da","di","du","van","von","and","&","at","in","for","on","with"
    };

    // V3.4.3 subset-alias test: after removing connective and legal-suffix noise, if one name's
    // significant tokens are a strict subset of the other's, the shorter form is a partial echo of
    // the longer entity within the SAME ranked list. Requires >=2 significant tokens on the shorter
    // side so standalone single-token entities are never merged into larger names that contain them.
    private static bool IsSubsetAlias(string first,string second)
    {
        var firstTokens=SignificantNameTokens(first);
        var secondTokens=SignificantNameTokens(second);
        if(firstTokens.Count<2||secondTokens.Count<2)return false;
        if(firstTokens.Count==secondTokens.Count)return false;
        var(shorter,longer)=firstTokens.Count<secondTokens.Count?(firstTokens,secondTokens):(secondTokens,firstTokens);
        return shorter.All(longer.Contains);
    }

    private static HashSet<string> SignificantNameTokens(string name)=>
        FullNameTokens(name)
            .Where(token=>!SubsetConnectiveTokens.Contains(token))
            .Select(token=>token.ToLowerInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    // V3.6.1: orders the pair by significant-token count and checks whether the shorter name is
    // mentioned on its own in the external evidence — if so the two names are sibling entities and
    // the subset-alias merge must not fire.
    private static bool SubsetNameIndependentlyAttested(string first,string second,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge)
    {
        var(shorterName,longerName)=SignificantNameTokens(first).Count<=SignificantNameTokens(second).Count?(first,second):(second,first);
        return HasExclusiveMention(shorterName,longerName,externalKnowledge);
    }

    private static IReadOnlyCollection<WideCandidateDto> ReweightCandidatesByClarificationAnswer(IReadOnlyCollection<WideCandidateDto> candidates,string answer,decimal boost)
    {
        var answerTokens=answer.Split([' ',',',';','/','(',')','-','—',':','.'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Where(token=>token.Length>2).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(answerTokens.Count==0)return candidates;
        var reweighted=candidates.Select(candidate=>
        {
            if(candidate.IsConstraintViolation)return(Candidate:candidate,Score:candidate.CompositeScore);
            var candidateText=$"{candidate.DisplayName} {candidate.Detail}";
            var candidateTokens=candidateText.Split([' ',',',';','/','(',')','-','—',':','.'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
                .Where(token=>token.Length>2).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(candidateTokens.Count==0)return(Candidate:candidate,Score:candidate.CompositeScore);
            var overlap=Math.Clamp((decimal)answerTokens.Count(candidateTokens.Contains)/answerTokens.Count,0,1);
            return(Candidate:candidate,Score:Math.Clamp(candidate.CompositeScore*(1m+boost*overlap),0,1));
        }).ToArray();
        return reweighted
            .OrderBy(entry=>entry.Candidate.IsConstraintViolation)
            .ThenByDescending(entry=>entry.Score)
            .Select((entry,index)=>entry.Candidate with{CompositeScore=entry.Score,RankNumber=index+1})
            .ToArray();
    }

    private static decimal ComputeAggregateConfidence(IReadOnlyCollection<WideBranchRecord> survivors)
    {
        if(survivors.Count==0)return 0m;
        // Evidence-weighted: grounded branches with evidence pull confidence up; interpretive branches contribute their raw confidence.
        var weighted=survivors.Select(branch=>branch.GroundingStatusCode=="GROUNDED"&&branch.EvidenceCount>0?Math.Clamp(branch.Confidence+.15m,0,1):branch.Confidence);
        return Math.Clamp(weighted.Max(),0,1);
    }

    // V2.6 deterministic ranking stability across information-round snapshots (no LLM involvement).
    // WinnerStability: fraction of consecutive snapshot pairs where the #1 candidate did not change.
    // TopKStability: average Jaccard overlap of the top-3 sets between consecutive snapshots.
    private static (decimal? Winner,decimal? TopK) ComputeRankingStability(IReadOnlyList<string[]> rankings)
    {
        var usable=rankings.Where(ranking=>ranking.Length>0).ToArray();
        if(usable.Length<2)return(null,null);
        var winnerStable=0;var topKOverlap=0m;var pairs=usable.Length-1;
        for(var index=1;index<usable.Length;index++)
        {
            if(string.Equals(usable[index-1][0],usable[index][0],StringComparison.OrdinalIgnoreCase))winnerStable++;
            var previousTop=usable[index-1].Take(3).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var currentTop=usable[index].Take(3).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var union=previousTop.Union(currentTop,StringComparer.OrdinalIgnoreCase).Count();
            topKOverlap+=union==0?1m:(decimal)previousTop.Intersect(currentTop,StringComparer.OrdinalIgnoreCase).Count()/union;
        }
        return(Math.Clamp((decimal)winnerStable/pairs,0,1),Math.Clamp(topKOverlap/pairs,0,1));
    }

    private static WideBranchDto ToDto(WideBranchRecord branch)=>new(branch.WideBranchId,branch.ParentWideBranchId,branch.LevelNumber,branch.BranchCode,branch.DisplayName,branch.Interpretation,branch.CapabilityCode,branch.SearchText,branch.GroundingStatusCode,branch.EvidenceCount,branch.Confidence,branch.ContinueNarrowing,branch.StopReason,branch.IsEliminated,branch.EliminationReason,branch.SortOrder){BranchStateCode=branch.BranchStateCode,InterpretationPrior=branch.InterpretationPrior,EvidenceSupport=branch.EvidenceSupport,PoloxiConfidence=branch.PoloxiConfidence,SemanticTypeCode=branch.SemanticTypeCode,BranchRoleCode=branch.BranchRoleCode};

    private static IReadOnlyCollection<WideAmbiguityGroupDto> BuildAmbiguityGroups(IReadOnlyCollection<WideBranchRecord> branches,IReadOnlyCollection<WideInterpretiveResultDto> interpretiveResults,IReadOnlyCollection<WideCandidateDto> candidates,IReadOnlyCollection<PoloxiEvidenceDto> evidence,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,WideQueryContract? queryContract)
    {
        var branchArray=branches.Where(branch=>!branch.IsEliminated).OrderBy(branch=>branch.LevelNumber).ThenBy(branch=>branch.SortOrder).ToArray();
        var roots=branchArray.Where(branch=>branch.LevelNumber==1).OrderByDescending(branch=>branch.PoloxiConfidence).ThenBy(branch=>branch.SortOrder).ToArray();
        if(roots.Length==0)return [];
        var byParent=branchArray.Where(branch=>branch.ParentWideBranchId is not null).ToLookup(branch=>branch.ParentWideBranchId!.Value);
        var resultNames=interpretiveResults.ToLookup(result=>result.BranchDisplayName,StringComparer.OrdinalIgnoreCase);
        var groups=new List<WideAmbiguityGroupDto>();
        foreach(var root in roots)
        {
            var groupBranches=GetDescendants(root,byParent).Prepend(root).ToArray();
            var groupBranchIds=groupBranches.Select(branch=>branch.WideBranchId).ToHashSet();
            var groupBranchNames=groupBranches.Select(branch=>branch.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var groupResults=interpretiveResults.Where(result=>groupBranchNames.Contains(result.BranchDisplayName)).ToArray();
            if(groupResults.Length==0&&resultNames[root.DisplayName].Any())groupResults=resultNames[root.DisplayName].ToArray();
            var groupCandidateNames=groupResults.SelectMany(result=>result.Items.Select(item=>item.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var groupCandidates=groupCandidateNames.Count==0?[]:candidates.Where(candidate=>groupCandidateNames.Contains(candidate.DisplayName)).ToArray();
            var groupEvidence=evidence.Where(item=>groupBranchIds.Contains(item.HierarchyBranchId)).ToArray();
            var groupKnowledge=externalKnowledge.Where(snippet=>groupBranchNames.Any(name=>$"{snippet.Query} {snippet.Title} {snippet.Snippet}".Contains(name,StringComparison.OrdinalIgnoreCase))).ToArray();
            var summary=groupResults.FirstOrDefault()?.Interpretation??root.Interpretation;
            groups.Add(new(root.WideBranchId,root.BranchCode,root.DisplayName,root.Interpretation,root.PoloxiConfidence,ResolveGroupSafetyRisk(queryContract,root),queryContract?.AnswerKind,queryContract?.CandidateKind)
            {
                InterpretationPrior=root.InterpretationPrior,
                EvidenceSupport=root.EvidenceSupport,
                PoloxiConfidence=root.PoloxiConfidence,
                Branches=groupBranches.Select(ToDto).ToArray(),
                InterpretiveResults=groupResults,
                Candidates=groupCandidates,
                Evidence=groupEvidence,
                ExternalKnowledge=groupKnowledge,
                Summary=summary
            });
        }
        return groups;
    }

    private static IEnumerable<WideBranchRecord> GetDescendants(WideBranchRecord parent,ILookup<Guid,WideBranchRecord> byParent)
    {
        foreach(var child in byParent[parent.WideBranchId].OrderBy(branch=>branch.LevelNumber).ThenBy(branch=>branch.SortOrder))
        {
            yield return child;
            foreach(var descendant in GetDescendants(child,byParent))yield return descendant;
        }
    }

    private static string? ResolveGroupSafetyRisk(WideQueryContract? queryContract,WideBranchRecord root)
    {
        if(queryContract?.SafetyRiskCode is{Length:>0}risk&&risk!="NONE")return risk;
        var text=$"{root.DisplayName} {root.Interpretation}";
        return ContainsAny(text,["structural","civil","bridge repair","collapse","hazard","dental","medical","electrical","fire","gas"])?"POSSIBLE":queryContract?.SafetyRiskCode;
    }

    // Accept only well-formed absolute https URLs so hallucinated or unsafe links never reach the UI.
    private static WideExternalReferenceDto[] MapExternalReferences(WideAnswerProposal answer)=>
        (answer.ExternalReferences??[]).Where(reference=>Uri.TryCreate(reference.Url,UriKind.Absolute,out var uri)&&uri.Scheme==Uri.UriSchemeHttps)
            .Take(6).Select(reference=>new WideExternalReferenceDto(reference.Title.Trim(),reference.Url.Trim(),reference.Source.Trim(),reference.Summary.Trim(),reference.BranchDisplayName.Trim())).ToArray();

    // Projects the Decision2 legal authorities into their labeled UI DTOs, VERIFIED-FIRST. Previously this
    // returned ONLY the shallow query-level LLM proposal list (driven by the whole question, so a personal-
    // injury matter surfaced generic "Personal Injury" authorities all marked UNVERIFIED), while the
    // branch-grounded authorities that actually PASSED the identity gate during retrieval were never shown.
    // Now the projection leads with the identity-verified legal snippets the pipeline retrieved per branch
    // (the same Deep-Citations grounding), deduped by citation name, and only then appends any LLM proposal
    // that was NOT already confirmed as an UNVERIFIED supplement. This never fabricates an authority: a
    // VERIFIED row exists only because a retrieved source passed AuthorityIdentityVerified.
    private static WideProposedAuthorityDto[] MapProposedLegalAuthorities(IReadOnlyList<ProposedLegalAuthority> proposed,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge)
    {
        // Verified legal evidence that cleared the mandatory identity gate and carries a usable citation name.
        // Restricted to snippets tagged with a legal AuthorityKind (Case/Statute/Regulation) so matter-corpus
        // documents — which also set AuthorityIdentityVerified but are uploaded files, not legal authorities —
        // never leak into the citation list.
        var admitted=externalKnowledge
            .Where(snippet=>snippet.AuthorityIdentityVerified
                &&!string.IsNullOrWhiteSpace(snippet.Title)
                &&!string.IsNullOrWhiteSpace(snippet.AuthorityKind))
            .ToArray();

        var result=new List<WideProposedAuthorityDto>();
        var seenNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1) VERIFIED-FIRST: one row per distinct verified authority name, highest-scoring snippet wins the
        // Url/relevance. Deterministic (no LLM): name comes from snippet.Title, kind from AuthorityKind.
        foreach(var group in admitted
            .GroupBy(snippet=>NormalizeIdentityText(snippet.Title),StringComparer.Ordinal)
            .Where(group=>!string.IsNullOrWhiteSpace(group.Key)))
        {
            var best=group.OrderByDescending(snippet=>snippet.Score).First();
            var name=best.Title.Trim();
            if(!seenNames.Add(name))continue;
            var kind=string.IsNullOrWhiteSpace(best.AuthorityKind)?"Authority":best.AuthorityKind.Trim();
            var relevance=string.IsNullOrWhiteSpace(best.Snippet)?string.Empty:best.Snippet.Trim();
            var url=Uri.TryCreate(best.Url,UriKind.Absolute,out var verifiedUri)&&verifiedUri.Scheme==Uri.UriSchemeHttps?best.Url:null;
            result.Add(new WideProposedAuthorityDto(name,kind,relevance,"VERIFIED"){Url=url});
        }

        // 2) UNVERIFIED SUPPLEMENTS: LLM proposals that no verified snippet confirmed, kept honestly labeled
        // so the attorney still sees the suggested leads without them masquerading as grounded evidence.
        foreach(var item in proposed)
        {
            if(admitted.Any(snippet=>SnippetMatchesAuthorityIdentity(snippet,item.Reference)))continue;
            if(string.IsNullOrWhiteSpace(item.Name)||!seenNames.Add(item.Name.Trim()))continue;
            var source=externalKnowledge.FirstOrDefault(snippet=>SnippetMatchesAuthorityIdentity(snippet,item.Reference))?.Url;
            var url=Uri.TryCreate(source,UriKind.Absolute,out var uri)&&uri.Scheme==Uri.UriSchemeHttps?source:null;
            result.Add(new WideProposedAuthorityDto(item.Name,item.Kind,item.Relevance,"UNVERIFIED"){Url=url});
        }

        return result.ToArray();
    }

    private static decimal? NormalizeScore(decimal? score)=>score is null?null:Math.Clamp(score.Value,0,1);

    // Interpretive result sets answered by the LLM for the interpretive narrowing paths, arranged with
    // Level 1 branches first, then by POLOXI branch-support confidence (prior + evidence, highest first).
    private static WideInterpretiveResultDto[] MapInterpretiveResults(WideAnswerProposal answer,IReadOnlyCollection<WideBranchRecord> survivors,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,bool includeAllLevels=false)
    {
        // The resolution set normally covers only INTERPRETIVE/Dormant branches. On a legal EVALUATE run the
        // numbered narrowing paths also include the atomic L3/L4+ factor branches (grounded/evaluated), so the
        // lookup must cover every interpretation-bearing survivor; otherwise those deeper results resolve to
        // Level 0 and render as "LN" instead of their true reasoning-hierarchy L-value.
        var resolutionBranches=survivors.Where(branch=>branch.GroundingStatusCode=="INTERPRETIVE"||branch.BranchStateCode==WideBranchStates.Dormant).ToArray();
        if(resolutionBranches.Length==0||includeAllLevels)
            resolutionBranches=survivors.Where(branch=>!string.IsNullOrWhiteSpace(branch.Interpretation)).ToArray();
        var interpretive=resolutionBranches.GroupBy(branch=>NormalizeBranchDisplayKey(branch.DisplayName),StringComparer.OrdinalIgnoreCase).ToDictionary(group=>group.Key,group=>(Level:group.Min(branch=>branch.LevelNumber),Confidence:group.Max(branch=>branch.PoloxiConfidence>0?branch.PoloxiConfidence:branch.Confidence),StateCode:group.OrderByDescending(branch=>branch.PoloxiConfidence>0?branch.PoloxiConfidence:branch.Confidence).First().BranchStateCode),StringComparer.OrdinalIgnoreCase);
        // The answer LLM may echo a slightly different display name than the stored branch name; without a
        // tolerant lookup every card silently falls back to the single shared answer confidence, which makes
        // all interpretive scores identical. Exact normalized match first, then the most specific containment
        // match so a child like "Best Affordability: Housing Costs" does not resolve to parent "Best Affordability".
        (int Level,decimal Confidence,string StateCode)? Resolve(string displayName)
        {
            var key=NormalizeBranchDisplayKey(displayName);
            if(interpretive.TryGetValue(key,out var exact))return exact;
            var partial=interpretive
                .Where(entry=>entry.Key.Contains(key,StringComparison.OrdinalIgnoreCase)||key.Contains(entry.Key,StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(entry=>entry.Key.Length)
                .ThenByDescending(entry=>entry.Value.Level)
                .FirstOrDefault();
            return partial.Key is null?null:partial.Value;
        }
        var externallyGrounded=externalKnowledge.Count>0;
        return (answer.InterpretiveResults??[]).Where(result=>result.Items is{Count:>0})
            .Select(result=>new WideInterpretiveResultDto(result.BranchDisplayName.Trim(),result.Interpretation.Trim(),Resolve(result.BranchDisplayName.Trim())?.Confidence??Math.Clamp(answer.Confidence,0,1),result.Items.OrderBy(item=>item.RankNumber).Select((item,index)=>new WideInterpretiveResultItemDto(item.RankNumber>0?item.RankNumber:index+1,item.Name.Trim(),item.Detail.Trim(),NormalizeScore(item.Score))).ToArray()){DataVolatility=result.DataVolatility?.Trim().ToUpperInvariant()=="TIME_SENSITIVE"?"TIME_SENSITIVE":"STABLE",IsExternallyGrounded=externallyGrounded,BranchStateCode=Resolve(result.BranchDisplayName.Trim())?.StateCode??WideBranchStates.Active,LevelNumber=Resolve(result.BranchDisplayName.Trim())?.Level??0,ScoreSource=Resolve(result.BranchDisplayName.Trim()) is null?"LLM":"POLOXI"})
            .OrderBy(result=>Resolve(result.BranchDisplayName)?.Level??int.MaxValue)
            .ThenByDescending(result=>result.Confidence).ToArray();
    }

    private static string BuildCatalog(IReadOnlyCollection<PoloxiCapabilityDto> capabilities)=>capabilities.Count==0?"(none — knowledge-only mode; capabilityCode must always be null)":string.Join('\n',capabilities.Select(capability=>$"{capability.CapabilityCode}: {capability.Description}; approved terms: {string.Join(", ",capability.ApprovedTerms)}; entity: {capability.EntityTypeCode}"));

    // -----------------------------------------------------------------------------------------------
    // V2.1 Query Contract Engine: separate what the query FIXES (hard constraints, entity type, output
    // requirements) from what actually needs disambiguation (ambiguous concepts). Fail-soft: any LLM
    // failure returns null and the pipeline degrades to V2 whole-query branching.
    // -----------------------------------------------------------------------------------------------
    private async Task<WideQueryContract?> ExtractQueryContractAsync(WideSearchRequest request,WideConfiguration configuration,CancellationToken cancellationToken)
    {
        try
        {
            var userPrompt=$"Question: {request.Query}{BuildMatterContextSection()}";
            if(_useDomainPack&&_decisionContracts.Count>0)
                userPrompt+="\nConfigured decision questions (routing only): "+JsonSerializer.Serialize(_decisionContracts.Select(c=>new{c.ContractCode,c.DecisionQuestion,c.Name}));
            VerifyMatterPrompt(userPrompt,"WIDE_QUERY_CONTRACT");
            var result=await aiProviderRouter.GenerateAsync(request.TenantId,"INTELLIGENCE_WIDE_INTENT",
                await GetWideSystemPromptAsync(request,IntelligencePromptCodes.WideQueryContract,cancellationToken),
                userPrompt,
                QueryContractSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"WIDE_QUERY_CONTRACT",null,request.CorrelationId,"Intelligent Search Wide"),MechanicalModel(configuration,request),cancellationToken);
            var proposal=JsonSerializer.Deserialize<WideQueryContractProposal>(result.Content,JsonOptions);
            if(proposal is null)return null;
            var contract=new WideQueryContract(proposal.EntityType,proposal.GeographicConstraint,proposal.RequestedCount,proposal.RankingConcept,proposal.HardConstraints??[],proposal.AmbiguousConcepts??[],proposal.OutputRequirements??[])
            {
                AnswerKind=NormalizeAnswerKind(configuration,proposal.AnswerKind),
                CandidateKind=NormalizeCandidateKind(proposal.CandidateKind),
                Intent=NormalizeNullable(proposal.Intent),
                TargetObject=NormalizeNullable(proposal.TargetObject),
                RequiredTerms=NormalizeTermList(proposal.RequiredTerms),
                ExcludedTerms=NormalizeTermList(proposal.ExcludedTerms),
                AmbiguousTerms=NormalizeTermList(proposal.AmbiguousTerms),
                SafetyRiskCode=NormalizeSafetyRiskCode(proposal.SafetyRiskCode,proposal.IsSafetySensitive),
                OutputShape=NormalizeNullable(proposal.OutputShape),
                RequiresClarification=proposal.RequiresClarification,
                ClarificationQuestion=NormalizeNullable(proposal.ClarificationQuestion),
                ClarificationTarget=NormalizeNullable(proposal.ClarificationTarget),
                ClarificationOptions=proposal.ClarificationOptions?.Where(option=>!string.IsNullOrWhiteSpace(option)).Select(option=>option.Trim()).Take(6).ToArray()??[],
                IsSafetySensitive=proposal.IsSafetySensitive
            };
            contract=ApplyStructuralQueryContract(contract,request.Query,request.MaximumResults);
            return ApplySelectionUpgradeGuard(configuration,contract,request.Query);
        }
        catch(Exception)when(!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    // -----------------------------------------------------------------------------------------------
    // V2.2 Information-Directed Exploration helpers.
    // The LLM proposes. Evidence informs. POLOXI decides — entropy and information gain are always
    // calculated deterministically in POLOXI code, never by the LLM.
    // -----------------------------------------------------------------------------------------------

    // Deterministic Shannon entropy over the eligible (ACTIVE/SECONDARY) ALTERNATIVE branch belief
    // distribution. V2.3: DIMENSION branches are jointly valid criteria, NOT competing hypotheses —
    // they never participate in winner-take-all entropy. PRUNED and DORMANT never inflate entropy.
    private static WideEntropyResult ComputeEntropy(IReadOnlyCollection<WideBranchRecord> branches)
    {
        var eligible=branches.Where(branch=>branch.BranchStateCode is WideBranchStates.Active or WideBranchStates.Secondary
                &&branch.SemanticTypeCode==WideBranchSemanticTypes.Alternative)
            .Select(branch=>Math.Max(branch.PoloxiConfidence,.0001m)).ToArray();
        return EntropyFromValues(eligible,WideEntropyBases.Branch);
    }

    // V2.3 candidate-signal entropy: when the hierarchy is dimension-dominated, uncertainty means
    // "which candidate wins", so entropy is measured over the deterministic candidate-signal
    // distribution (mention-weighted evidence support), never over complementary dimensions.
    private static WideEntropyResult ComputeCandidateEntropy(IReadOnlyCollection<string> candidateNames,IReadOnlyCollection<PoloxiEvidenceDto> evidence,IReadOnlyCollection<WideExternalKnowledgeSnippet> knowledge)
    {
        var signals=ComputeCandidateSignals(candidateNames,evidence,knowledge).Values.Select(value=>Math.Max(value,.0001m)).ToArray();
        return EntropyFromValues(signals,WideEntropyBases.Candidate);
    }

    // V3.6 Fix A — competition-outcome entropy: mention-signal entropy saturates near 100% for
    // well-known candidates (every city is mentioned everywhere, so signals are nearly uniform) and
    // says "all candidates have evidence" rather than "we do not know who wins". After the Candidate
    // Competition produces evidence-weighted quality scores, the true remaining uncertainty is the
    // entropy of the WINNER-probability distribution. Quality scores are converted to winner
    // probabilities via softmax with a sharpening temperature so real quality gaps (75% vs 52%)
    // translate into genuinely lower measured uncertainty. Deterministic and zero-LLM.
    private static WideEntropyResult ComputeCompetitionOutcomeEntropy(IReadOnlyCollection<WideCandidateDto> candidates)
    {
        const double Temperature=.1;
        var qualities=candidates.Where(candidate=>!candidate.IsConstraintViolation).Select(candidate=>(double)candidate.QualityScore).ToArray();
        if(qualities.Length<2)return new(0m,0m,0m,qualities.Length){EntropyBasisCode=WideEntropyBases.Candidate};
        var max=qualities.Max();
        var weights=qualities.Select(quality=>Math.Max((decimal)Math.Exp((quality-max)/Temperature),.0000001m)).ToArray();
        return EntropyFromValues(weights,WideEntropyBases.Candidate);
    }

    // V2.3 basis selection: competing ALTERNATIVE branches use branch entropy; a dimension-dominated
    // hierarchy (fewer than 2 competing alternatives) switches to candidate-competition entropy.
    // V2.5 regression fix: ranking/recommendation queries (the contract fixes a rankingConcept or a
    // requestedCount) are ALWAYS a "which candidate wins" problem — their root branches are
    // complementary dimensions even when the proposer mislabels them ALTERNATIVE — so the CANDIDATE
    // basis takes precedence whenever a competitive candidate universe exists.
    // Before any candidates are known, uncertainty is reported as maximal on the CANDIDATE basis so
    // information rounds keep investigating instead of falsely reporting resolution.
    // V3.1 answer-kind routing: the FIRST LLM reply (the query contract) decides the task type the
    // whole pipeline commits to. CONTENT_ENUMERATION means the requested items are pieces of content
    // (questions, tips, steps, examples), not named entities — the Candidate Competition and the
    // Output Contract are category errors for such queries. The value is LLM-proposed but validated
    // to a strict enumeration; anything unrecognized degrades to null (pre-V3.1 heuristics).
    private const string AnswerKindEntityRanking="ENTITY_RANKING";
    private const string AnswerKindContentEnumeration="CONTENT_ENUMERATION";
    private const string AnswerKindSingleAnswer="SINGLE_ANSWER";
    private const string AnswerKindTechnicalRecommendation="TECHNICAL_RECOMMENDATION";
    private const string AnswerKindDiagnosticProcedure="DIAGNOSTIC_PROCEDURE";
    private const string AnswerKindClarificationRequired="CLARIFICATION_REQUIRED";
    // V3.17 RESOLUTION: compute/adjudicate/decide a specific outcome (a value, an amount, a reason, a
    // determination) rather than rank named entities. When candidate competition legitimately finds
    // nothing to rank, POLOXI must still deliver a structured determinacy verdict + blocking inputs +
    // best-supported reason + citations, not bare interpretive prose.
    private const string AnswerKindResolution="RESOLUTION";
    private const string CandidateKindNamedEntity="NAMED_ENTITY";
    private const string CandidateKindActionableSolution="ACTIONABLE_SOLUTION";
    private const string CandidateKindDiagnosticStep="DIAGNOSTIC_STEP";
    private const string CandidateKindProcedureStep="PROCEDURE_STEP";

    // V3.3: answer kinds are recognized against the POLOXI.AnswerKind lookup table (DB is the source
    // of truth) so new kinds (COMPARISON, YES_NO, ...) can be added without recompiling. When the
    // table is empty the pre-V3.3 compiled constants remain as fail-safe fallbacks. Anything not
    // recognized degrades to null (full pipeline, thoroughness over speed).
    private static string? NormalizeAnswerKind(WideConfiguration configuration,string? value)
    {
        var normalized=value?.Trim().ToUpperInvariant();
        if(string.IsNullOrEmpty(normalized))return null;
        var builtIn=normalized switch
        {
            AnswerKindEntityRanking=>AnswerKindEntityRanking,
            AnswerKindContentEnumeration=>AnswerKindContentEnumeration,
            AnswerKindSingleAnswer=>AnswerKindSingleAnswer,
            AnswerKindTechnicalRecommendation=>AnswerKindTechnicalRecommendation,
            AnswerKindDiagnosticProcedure=>AnswerKindDiagnosticProcedure,
            AnswerKindClarificationRequired=>AnswerKindClarificationRequired,
            AnswerKindResolution=>AnswerKindResolution,
            _=>null
        };
        if(builtIn is not null)return builtIn;
        if(configuration.AnswerKinds.Count>0)
            return configuration.AnswerKinds.FirstOrDefault(kind=>kind.AnswerKindCode==normalized)?.AnswerKindCode;
        return null;
    }

    private static string? NormalizeCandidateKind(string? value)
    {
        var normalized=value?.Trim().ToUpperInvariant();
        if(string.IsNullOrEmpty(normalized))return null;
        return normalized switch
        {
            CandidateKindNamedEntity=>CandidateKindNamedEntity,
            CandidateKindActionableSolution=>CandidateKindActionableSolution,
            CandidateKindDiagnosticStep=>CandidateKindDiagnosticStep,
            CandidateKindProcedureStep=>CandidateKindProcedureStep,
            _=>null
        };
    }

    private static string? NormalizeNullable(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim();
    private static IReadOnlyCollection<string> NormalizeTermList(IReadOnlyCollection<string>? terms,int maxItems=10)=>terms?.Select(NormalizeTerm)
        .Where(term=>term.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).Take(maxItems).ToArray()??[];

    private static string NormalizeTerm(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return string.Empty;
        var term=value.Trim(' ','"','\'','`',':','-','–','—');
        term=System.Text.RegularExpressions.Regex.Replace(term,@"\s+"," ").Trim();
        term=System.Text.RegularExpressions.Regex.Replace(term,@"^(?:a|an|the)\s+",string.Empty,System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant).Trim();
        return term.Length>120?term[..120].Trim():term;
    }

    private static string? NormalizeSafetyRiskCode(string? safetyRiskCode,bool isSafetySensitive)
    {
        var normalized=NormalizeNullable(safetyRiskCode)?.ToUpperInvariant().Replace(' ','_');
        if(normalized is "NONE" or "LOW" or "MEDIUM" or "HIGH")return normalized;
        return isSafetySensitive?"MEDIUM":"NONE";
    }

    private static WideQueryContract ApplyStructuralQueryContract(WideQueryContract contract,string query,int maximumResults)
    {
        var requestedCount=contract.RequestedCount??ExtractRequestedCount(query);
        requestedCount=requestedCount is null?null:Math.Clamp(requestedCount.Value,1,Math.Clamp(maximumResults,1,100));
        var requiredTerms=MergeTerms(contract.RequiredTerms,ExtractTerms(RequiredTermPattern,query));
        var excludedTerms=MergeTerms(contract.ExcludedTerms,ExtractTerms(ExcludedTermPattern,query));
        var ambiguousTerms=MergeTerms(contract.AmbiguousTerms,contract.AmbiguousConcepts);
        return contract with
        {
            RequestedCount=requestedCount,
            RequiredTerms=requiredTerms,
            ExcludedTerms=excludedTerms,
            AmbiguousTerms=ambiguousTerms,
            Intent=NormalizeNullable(contract.Intent)??InferIntent(query,contract),
            TargetObject=NormalizeNullable(contract.TargetObject)??NormalizeNullable(contract.EntityType),
            SafetyRiskCode=NormalizeSafetyRiskCode(contract.SafetyRiskCode,contract.IsSafetySensitive),
            OutputShape=NormalizeNullable(contract.OutputShape)??InferOutputShape(query,requestedCount)
        };
    }

    private static IReadOnlyCollection<string> MergeTerms(params IReadOnlyCollection<string>[] termSets)=>termSets.SelectMany(term=>term)
        .Select(NormalizeTerm).Where(term=>term.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray();

    private static IReadOnlyCollection<string> ExtractTerms(System.Text.RegularExpressions.Regex pattern,string query)
    {
        var terms=new List<string>();
        foreach(System.Text.RegularExpressions.Match match in pattern.Matches(query))
        {
            var clause=match.Groups["term"].Value;
            foreach(var part in System.Text.RegularExpressions.Regex.Split(clause,@"\s+(?:and|or)\s+|/|\\"))
            {
                var term=NormalizeTerm(System.Text.RegularExpressions.Regex.Replace(part,@"\b(?:but|while|unless|except)\b.*$",string.Empty,System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant));
                if(term.Length>0)terms.Add(term);
            }
        }
        return terms.Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
    }

    private static int? ExtractRequestedCount(string query)
    {
        var match=RequestedCountPattern.Match(query);
        if(!match.Success)return null;
        var value=match.Groups["count"].Value;
        if(int.TryParse(value,out var count))return count;
        return value.ToLowerInvariant() switch
        {
            "one"=>1,"two"=>2,"three"=>3,"four"=>4,"five"=>5,"six"=>6,"seven"=>7,"eight"=>8,"nine"=>9,"ten"=>10,
            "eleven"=>11,"twelve"=>12,"fifteen"=>15,"twenty"=>20,
            _=>null
        };
    }

    private static string? InferIntent(string query,WideQueryContract contract)
    {
        if(RepairIntentPattern.IsMatch(query))return "diagnose_or_fix";
        if(!string.IsNullOrWhiteSpace(contract.RankingConcept)||SelectionVerbPattern.IsMatch(query)||RequestedCountPattern.IsMatch(query))return "rank_or_select";
        if(EnumerationIntentPattern.IsMatch(query))return "enumerate";
        return null;
    }

    private static string InferOutputShape(string query,int? requestedCount)
    {
        if(RepairIntentPattern.IsMatch(query))return "steps";
        if(requestedCount is >1||EnumerationIntentPattern.IsMatch(query))return "ranked_list";
        if(query.Contains("compare",StringComparison.OrdinalIgnoreCase)||query.Contains("versus",StringComparison.OrdinalIgnoreCase)||query.Contains(" vs ",StringComparison.OrdinalIgnoreCase))return "comparison";
        return "answer";
    }

    private static WideAnswerKindDefinition? FindAnswerKind(WideConfiguration configuration,string? answerKindCode)=>
        string.IsNullOrWhiteSpace(answerKindCode)?null:configuration.AnswerKinds.FirstOrDefault(kind=>kind.AnswerKindCode.Equals(answerKindCode.Trim(),StringComparison.OrdinalIgnoreCase));

    // V3.7 selection-upgrade guard: "choose/select/pick exactly one named entity" is a ranking with
    // requestedCount=1, NOT a single factual answer. Any model (mini or premium) reliably misreads
    // "select exactly one" as SINGLE_ANSWER, which turns off the Candidate Competition and funnels the
    // run to an ungrounded interpretive pick. When the contract itself proves entity competition (an
    // entityType plus a rankingConcept or an explicit selection verb in the query), deterministically
    // upgrade to ENTITY_RANKING. Never fires for factual/definitional questions (no entityType) and
    // never downgrades a kind — it only ever ADDS rigor.
    private static readonly System.Text.RegularExpressions.Regex SelectionVerbPattern=new(@"\b(choose|select|pick)\b|\bwhich\s+one\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex RepairIntentPattern=new(@"\b(how\s+do\s+i\s+)?(fix|repair|troubleshoot|resolve|diagnose|optimi[sz]e|reduce|prevent)\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex EnumerationIntentPattern=new(@"\b(list|enumerate|types?|examples?|categories|top\s+\d+|top\s+ten|options)\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex RequestedCountPattern=new(@"\b(?:top|best|first)\s+(?<count>\d{1,3}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|fifteen|twenty)\b|\b(?<count>\d{1,3})\s+(?:best|options|choices|recommendations|results|items|candidates)\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.Compiled|System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex RequiredTermPattern=new(@"\b(?:must|should|needs?\s+to|has\s+to|required\s+to)\s+(?:include|contain|have|support|use|be|with)\s+(?<term>[^,.;?]+)",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.Compiled|System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex ExcludedTermPattern=new(@"\b(?:exclude|excluding|without|avoid|except|no|not)\s+(?<term>[^,.;?]+)",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.Compiled|System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex AmbiguousBridgePattern=new(@"\bbridge\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex BridgeDomainQualifierPattern=new(@"\b(road|highway|structural|civil|network|ethernet|software|integration|api|dental|tooth|card|game)\s+bridge\b|\bbridge\s+(network|interface|adapter|api|integration|dental|tooth|repair|structure|deck|span)\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.Compiled);
    private static WideQueryContract ApplySelectionUpgradeGuard(WideConfiguration configuration,WideQueryContract contract,string query)
    {
        if(!string.Equals(contract.AnswerKind,AnswerKindSingleAnswer,StringComparison.OrdinalIgnoreCase))return contract;
        if(string.IsNullOrWhiteSpace(contract.EntityType))return contract;
        var hasSelectionIntent=!string.IsNullOrWhiteSpace(contract.RankingConcept)||SelectionVerbPattern.IsMatch(query);
        if(!hasSelectionIntent)return contract;
        // Only upgrade to a kind the tenant actually recognizes (DB lookup first, compiled fallback).
        if(NormalizeAnswerKind(configuration,AnswerKindEntityRanking)is not{Length:>0}rankingKind)return contract;
        return contract with{AnswerKind=rankingKind,RequestedCount=contract.RequestedCount??1};
    }

    private static WideQueryContract? RefineQueryContractForAmbiguity(WideConfiguration configuration,WideQueryContract? contract,string query)
    {
        var refined=contract??new(null,null,null,null,[],[],[]);
        var isRepairOrOptimization=RepairIntentPattern.IsMatch(query);
        if(isRepairOrOptimization&&string.Equals(refined.AnswerKind,AnswerKindContentEnumeration,StringComparison.OrdinalIgnoreCase)&&!EnumerationIntentPattern.IsMatch(query))
            refined=refined with{AnswerKind=NormalizeAnswerKind(configuration,AnswerKindDiagnosticProcedure)??AnswerKindDiagnosticProcedure};
        if(isRepairOrOptimization&&string.IsNullOrWhiteSpace(refined.CandidateKind))
            refined=refined with{CandidateKind=query.Contains("how",StringComparison.OrdinalIgnoreCase)?CandidateKindProcedureStep:CandidateKindActionableSolution};
        if(AmbiguousBridgePattern.IsMatch(query)&&!BridgeDomainQualifierPattern.IsMatch(query)&&!refined.RequiresClarification)
        {
            refined=refined with
            {
                AnswerKind=NormalizeAnswerKind(configuration,AnswerKindClarificationRequired)??AnswerKindClarificationRequired,
                CandidateKind=CandidateKindDiagnosticStep,
                RequiresClarification=true,
                ClarificationTarget="bridge meaning",
                ClarificationQuestion="What kind of bridge do you mean?",
                ClarificationOptions=["Physical road/structural bridge","Network bridge","Software/integration bridge","Dental bridge","Card/game bridge","Something else"],
                IsSafetySensitive=true,
                AmbiguousConcepts=refined.AmbiguousConcepts.Concat(["bridge"]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            };
        }
        return refined;
    }

    // Clarification-off downgrade: when EnableClarificationGate is false the pipeline must never stop to
    // ask the user, so a CLARIFICATION_REQUIRED contract is converted into a normal answerable contract.
    // AnswerKind is cleared to null (full pipeline, thoroughness over speed) unless the tenant recognizes
    // ENTITY_RANKING, in which case a ranking task is preferred so the Candidate x Branch competition runs
    // and a Top-N ranking is produced. Clarification prompt fields are stripped so no question surfaces.
    private static WideQueryContract? DowngradeClarificationContract(WideConfiguration configuration,WideQueryContract? contract)
    {
        if(contract is null)return null;
        var isClarificationKind=string.Equals(contract.AnswerKind,AnswerKindClarificationRequired,StringComparison.OrdinalIgnoreCase);
        if(!contract.RequiresClarification&&!isClarificationKind)return contract;
        var downgradedKind=isClarificationKind
            ?NormalizeAnswerKind(configuration,AnswerKindEntityRanking)
            :contract.AnswerKind;
        // The clarification classifier also stamps CandidateKind=DIAGNOSTIC_STEP, which makes
        // IsValidCandidateForContract admit only action-style names and reject named entities (cities,
        // places, products). That would leave candidate competition with zero admissible candidates,
        // so when the answer kind becomes a ranking we reset the candidate kind to NAMED_ENTITY.
        var downgradedCandidateKind=isClarificationKind
            &&contract.CandidateKind is CandidateKindDiagnosticStep or CandidateKindActionableSolution or CandidateKindProcedureStep
            ?CandidateKindNamedEntity
            :contract.CandidateKind;
        return contract with
        {
            AnswerKind=downgradedKind,
            CandidateKind=downgradedCandidateKind,
            RequiresClarification=false,
            ClarificationQuestion=null,
            ClarificationTarget=null,
            ClarificationOptions=[]
        };
    }


    private static bool SkipsCandidateCompetition(WideConfiguration configuration,WideQueryContract? queryContract)
    {
        if(FindAnswerKind(configuration,queryContract?.AnswerKind)is{}definition)return!definition.RunsCandidateCompetition;
        return queryContract?.AnswerKind is AnswerKindContentEnumeration or AnswerKindTechnicalRecommendation or AnswerKindDiagnosticProcedure or AnswerKindClarificationRequired;
    }

    // V3.2 answer-kind budgets, V3.3 data-driven: kind-specific budgets come from the lookup table's
    // per-kind columns; the five per-kind config keys remain only as compiled fallbacks. A kind depth
    // ceiling of 0 (or null rounds) means "use the full default"; budgets only ever SHRINK the
    // defaults, never expand them. Unknown/null kinds always run the full pipeline.
    private static(int DepthCeiling,int InformationRounds,bool RoutingApplied)ResolveAnswerKindBudgets(WideConfiguration configuration,WideQueryContract? queryContract)
    {
        if(!configuration.EnableAnswerKindRouting)
            return(configuration.AbsoluteDepthCeiling,configuration.MaximumInformationRounds,false);
        var(kindDepth,kindRounds)=FindAnswerKind(configuration,queryContract?.AnswerKind)is{}definition
            ?(definition.DepthCeiling,definition.MaxInformationRounds??configuration.MaximumInformationRounds)
            :queryContract?.AnswerKind switch
            {
                AnswerKindContentEnumeration=>(configuration.ContentEnumerationDepthCeiling,configuration.ContentEnumerationMaxInformationRounds),
                AnswerKindSingleAnswer=>(configuration.SingleAnswerDepthCeiling,configuration.SingleAnswerMaxInformationRounds),
                _=>(0,configuration.MaximumInformationRounds)
            };
        var depthCeiling=kindDepth>0?Math.Min(kindDepth,configuration.AbsoluteDepthCeiling):configuration.AbsoluteDepthCeiling;
        var informationRounds=Math.Min(kindRounds,configuration.MaximumInformationRounds);
        return(depthCeiling,informationRounds,depthCeiling<configuration.AbsoluteDepthCeiling||informationRounds<configuration.MaximumInformationRounds);
    }

    private static WideEntropyResult ComputeUncertainty(WideConfiguration configuration,IReadOnlyCollection<WideBranchRecord> branches,IReadOnlyCollection<string> candidateNames,IReadOnlyCollection<PoloxiEvidenceDto> evidence,IReadOnlyCollection<WideExternalKnowledgeSnippet> knowledge,WideQueryContract? queryContract)
    {
        // V3.1: a content-enumeration query is NEVER a "which candidate wins" problem — its
        // "candidates" would be topic vocabulary fragments, not competing entities.
        // V3.7: a choose-exactly-one selection (RequestedCount == 1 with a ranking concept or
        // ENTITY_RANKING kind) is still a candidate competition — one winner must beat the field.
        var isRankingQuery=!SkipsCandidateCompetition(configuration,queryContract)
            &&queryContract is not null&&(!string.IsNullOrWhiteSpace(queryContract.RankingConcept)||queryContract.RequestedCount is >=1);
        if(isRankingQuery&&candidateNames.Count>=2)return ComputeCandidateEntropy(candidateNames,evidence,knowledge);
        var alternativeCount=branches.Count(branch=>branch.BranchStateCode is WideBranchStates.Active or WideBranchStates.Secondary
            &&branch.SemanticTypeCode==WideBranchSemanticTypes.Alternative);
        if(alternativeCount>=2&&!isRankingQuery)return ComputeEntropy(branches);
        if(candidateNames.Count>=2)return ComputeCandidateEntropy(candidateNames,evidence,knowledge);
        return new(0m,0m,1m,0){EntropyBasisCode=WideEntropyBases.Candidate};
    }

    private static WideEntropyResult EntropyFromValues(IReadOnlyCollection<decimal> values,string basisCode)
    {
        if(values.Count<2)return new(0m,0m,0m,values.Count){EntropyBasisCode=basisCode};
        var total=values.Sum();
        var entropy=0d;
        foreach(var value in values)
        {
            var p=(double)(value/total);
            entropy-=p*Math.Log2(p);
        }
        var maxEntropy=Math.Log2(values.Count);
        var normalized=maxEntropy<=0?0m:Math.Clamp((decimal)(entropy/maxEntropy),0,1);
        return new(Math.Round((decimal)entropy,4),Math.Round((decimal)maxEntropy,4),Math.Round(normalized,4),values.Count){EntropyBasisCode=basisCode};
    }

    // Deterministic conversion of an LLM categorical judgment (VERY_LOW..VERY_HIGH) to a configured value.
    private static decimal CategoryValue(WideConfiguration configuration,string category)=>category.Trim().ToUpperInvariant() switch
    {
        WideInformationCategories.VeryLow=>configuration.VeryLowInformationValue,
        WideInformationCategories.Low=>configuration.LowInformationValue,
        WideInformationCategories.Medium=>configuration.MediumInformationValue,
        WideInformationCategories.High=>configuration.HighInformationValue,
        WideInformationCategories.VeryHigh=>configuration.VeryHighInformationValue,
        _=>configuration.MediumInformationValue
    };

    // Reject malformed estimator output: every category must be an allowed value.
    private static bool ValidateCategories(WideInformationTargetProposal target)
    {
        static bool Valid(string value)=>WideInformationCategories.All.Contains(value.Trim().ToUpperInvariant());
        return Valid(target.Uncertainty)&&Valid(target.RankingImpact)&&Valid(target.CandidateDiscrimination)
            &&Valid(target.EvidenceAvailability)&&Valid(target.Novelty)&&Valid(target.Redundancy)
            &&target.PredictedRankingChanges.All(prediction=>
                prediction.Direction.Trim().ToUpperInvariant() is "UP" or "DOWN"
                &&prediction.Magnitude.Trim().ToUpperInvariant() is "NONE" or "LOW" or "MEDIUM" or "HIGH");
    }

    // Deterministic candidate signal: how strongly a candidate name is currently supported by the
    // evidence pool — the sum of relevance scores of enterprise evidence items and external snippets
    // that mention the candidate, saturated into 0..1 (raw/(1+raw)) so it always fits the
    // DECIMAL(5,4) ScoreBefore/ScoreAfter columns while preserving ordering and relative change.
    // Purely mechanical; used to verify LLM ranking-change predictions (baseline before targeted
    // retrieval, re-measured after). Never produced by the LLM.
    private static Dictionary<string,decimal> ComputeCandidateSignals(IReadOnlyCollection<string> candidates,IReadOnlyCollection<PoloxiEvidenceDto> evidence,IReadOnlyCollection<WideExternalKnowledgeSnippet> knowledge)
    {
        var signals=new Dictionary<string,decimal>(StringComparer.OrdinalIgnoreCase);
        foreach(var candidate in candidates)
        {
            // V3.6.1: a candidate contained in a LONGER sibling candidate's name ("Rolling Hills" in
            // "Rolling Hills Estates") substring-matches every snippet naming only the sibling; such
            // matches credit the wrong entity. Sibling names are stripped before the mention test so
            // each candidate is scored only on text that names IT.
            var longerSiblings=candidates.Where(other=>other.Length>candidate.Length&&other.Contains(candidate,StringComparison.OrdinalIgnoreCase)).ToArray();
            var raw=evidence.Where(item=>Mentions(item.Title,candidate,longerSiblings)||Mentions(item.Excerpt,candidate,longerSiblings)).Sum(item=>item.RelevanceScore)
                +knowledge.Where(item=>Mentions(item.Title,candidate,longerSiblings)||Mentions(item.Snippet,candidate,longerSiblings)).Sum(item=>item.Score);
            signals[candidate]=Math.Round(raw/(1m+raw),4);
        }
        return signals;
        static bool Mentions(string? text,string candidate,string[] longerSiblings)
        {
            if(text?.Contains(candidate,StringComparison.OrdinalIgnoreCase)!=true)return false;
            foreach(var sibling in longerSiblings)text=text!.Replace(sibling,string.Empty,StringComparison.OrdinalIgnoreCase);
            return text!.Contains(candidate,StringComparison.OrdinalIgnoreCase);
        }
    }

    private static decimal ComputeCandidateBranchSignal(string candidate,WideBranchRecord branch,IReadOnlyCollection<WideExternalKnowledgeSnippet> knowledge)
    {
        var candidateKeys=CandidateMatchKeys(candidate);
        var display=NormalizeBranchDisplayKey(branch.DisplayName);
        var branchKeys=new[]{branch.DisplayName,display,System.Text.RegularExpressions.Regex.Replace(display,@"^Best\s+(by|for)\s+",string.Empty,System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant),branch.SearchText}
            .Where(key=>!string.IsNullOrWhiteSpace(key)&&key!.Trim().Length>=4)
            .Select(key=>key!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var raw=0m;
        foreach(var snippet in knowledge)
        {
            var candidateText=$"{snippet.Title} {snippet.Snippet}";
            if(!candidateKeys.Any(key=>candidateText.Contains(key,StringComparison.OrdinalIgnoreCase)))continue;
            var branchText=$"{snippet.Query} {snippet.Title} {snippet.Snippet}";
            if(branchKeys.Length>0&&!branchKeys.Any(key=>branchText.Contains(key,StringComparison.OrdinalIgnoreCase)))continue;
            raw+=Math.Clamp(snippet.Score,0,1);
        }
        return Math.Round(raw/(1m+raw),4);
    }

    private static IReadOnlyDictionary<string,IReadOnlyDictionary<Guid,decimal>> CompileMetricNormalizedScores(IReadOnlyCollection<(string Name,string? Detail)> candidates,IReadOnlyCollection<WideBranchRecord> branches,IReadOnlyCollection<WideExternalKnowledgeSnippet> knowledge)
    {
        var valuesByBranch=new Dictionary<Guid,List<(string Candidate,decimal Value)>>();
        foreach(var branch in branches)
        {
            if(!IsStructuredMetricBranch(branch))continue;
            foreach(var candidate in candidates)
            {
                if(TryExtractCandidateBranchMetric(candidate.Name,branch,knowledge,out var value))
                {
                    if(!valuesByBranch.TryGetValue(branch.WideBranchId,out var values))valuesByBranch[branch.WideBranchId]=values=[];
                    values.Add((candidate.Name,value));
                }
            }
        }
        var scores=new Dictionary<string,Dictionary<Guid,decimal>>(StringComparer.OrdinalIgnoreCase);
        foreach(var(branchId,values)in valuesByBranch)
        {
            var distinct=values.GroupBy(item=>item.Candidate,StringComparer.OrdinalIgnoreCase).Select(group=>(Candidate:group.Key,Value:group.Average(item=>item.Value))).ToArray();
            if(distinct.Length<2)continue;
            var min=distinct.Min(item=>item.Value);
            var max=distinct.Max(item=>item.Value);
            if(max<=min)continue;
            var branch=branches.First(item=>item.WideBranchId==branchId);
            var lowerIsBetter=IsLowerMetricBetter(branch);
            foreach(var item in distinct)
            {
                var normalized=(item.Value-min)/(max-min);
                if(lowerIsBetter)normalized=1m-normalized;
                if(!scores.TryGetValue(item.Candidate,out var candidateScores))scores[item.Candidate]=candidateScores=[];
                candidateScores[branchId]=Math.Clamp(normalized,0,1);
            }
        }
        return scores.ToDictionary(entry=>entry.Key,entry=>(IReadOnlyDictionary<Guid,decimal>)entry.Value,StringComparer.OrdinalIgnoreCase);
    }

    // V3.10.5: only DisplayName + SearchText are inspected — branch Interpretation text is
    // boilerplate ("Ranking ... based on ...") that made EVERY branch match generic tokens like
    // "ranking"/"rate", so the deterministic metric override hijacked qualitative dimensions.
    // Tokens are restricted to explicitly quantitative concepts; subjective ones (score, rating,
    // rank, ranking, growth, average alone) no longer qualify.
    private static bool IsStructuredMetricBranch(WideBranchRecord branch)
    {
        var text=$"{branch.DisplayName} {branch.SearchText}";
        return ContainsAny(text,["cost","costs","price","prices","rent","rental","median","crime rate","commute time","minutes","population","income","salary"]);
    }

    private static bool TryExtractCandidateBranchMetric(string candidate,WideBranchRecord branch,IReadOnlyCollection<WideExternalKnowledgeSnippet> knowledge,out decimal value)
    {
        var candidateKeys=CandidateMatchKeys(candidate);
        var branchText=NormalizeBranchDisplayKey($"{branch.DisplayName} {branch.Interpretation} {branch.SearchText}");
        // V3.10.5 unit-aware extraction: the branch's metric category dictates which number tokens
        // are admissible. Monetary branches accept only $-prefixed or magnitude-suffixed values;
        // rate branches accept only percentages. Bare numbers (years, list positions, star ratings)
        // previously polluted the average and fabricated metrics that displaced real LLM scores.
        var monetary=ContainsAny(branchText,["cost","costs","price","prices","rent","rental","income","salary"]);
        var percentBased=ContainsAny(branchText,["crime rate","percent","vacancy","unemployment"]);
        var numbers=new List<decimal>();
        var hosts=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var snippet in knowledge)
        {
            var text=$"{snippet.Title} {snippet.Snippet}";
            if(!candidateKeys.Any(key=>text.Contains(key,StringComparison.OrdinalIgnoreCase)))continue;
            if(!BranchMetricTextMatches(branchText,$"{snippet.Query} {text}"))continue;
            var matchedAny=false;
            foreach(System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(text,@"(?<![\w.])\$?\d{1,3}(?:,\d{3})*(?:\.\d+)?\s*(?:%|percent|k|m|million|thousand)?",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            {
                var token=match.Value.Trim();
                var lower=token.ToLowerInvariant();
                var hasDollar=token.StartsWith('$');
                var hasPercent=lower.Contains('%')||lower.EndsWith("percent");
                var hasMagnitude=System.Text.RegularExpressions.Regex.IsMatch(lower,@"(k|m|million|thousand)$");
                if(monetary&&!(hasDollar||hasMagnitude))continue;
                if(!monetary&&percentBased&&!hasPercent)continue;
                if(TryParseMetricNumber(token,out var parsed)){numbers.Add(parsed);matchedAny=true;}
            }
            if(!matchedAny)continue;
            var host=Uri.TryCreate(snippet.Url,UriKind.Absolute,out var uri)?uri.Host:snippet.Url??string.Empty;
            if(!string.IsNullOrWhiteSpace(host))hosts.Add(host);
        }
        // Minimum independent-host requirement: a metric derived from a single source is not trusted
        // enough to influence the Candidate × Branch matrix.
        value=numbers.Count==0?0:numbers.Average();
        return numbers.Count>0&&hosts.Count>=2;
    }

    private static bool BranchMetricTextMatches(string branchText,string snippetText)
    {
        var tokens=System.Text.RegularExpressions.Regex.Matches(branchText.ToLowerInvariant(),@"[a-z]{4,}")
            .Select(match=>match.Value)
            .Where(token=>token is not "best" and not "ranking" and not "places" and not "based" and not "south" and not "angeles")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToArray();
        return tokens.Length==0||tokens.Any(token=>snippetText.Contains(token,StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryParseMetricNumber(string text,out decimal value)
    {
        var normalized=System.Text.RegularExpressions.Regex.Replace(text.Trim().Replace("$",string.Empty).Replace(",",string.Empty).Replace("%",string.Empty),@"\bpercent\b",string.Empty,System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant).Trim();
        var lower=normalized.ToLowerInvariant();
        var multiplier=lower.EndsWith("k")?1000m:lower.EndsWith("m")?1000000m:lower.EndsWith("million")?1000000m:lower.EndsWith("thousand")?1000m:1m;
        normalized=System.Text.RegularExpressions.Regex.Replace(normalized,@"\s*(k|m|million|thousand)$",string.Empty,System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant).Trim();
        if(decimal.TryParse(normalized,System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,out value))
        {
            value*=multiplier;
            return true;
        }
        value=0;
        return false;
    }

    private static bool IsLowerMetricBetter(WideBranchRecord branch)
    {
        var text=$"{branch.DisplayName} {branch.Interpretation} {branch.SearchText}";
        return ContainsAny(text,["cost","costs","price","prices","rent","rental","tax","taxes","crime","traffic","commute time","delay","rate"])
            &&!ContainsAny(text,["school rating","score","quality score","income","salary","growth","access"]);
    }

    // Dense rank of candidate signals (1 = strongest). Ranks are relative to the round's predicted
    // candidates only — enough to grade predicted UP/DOWN movement deterministically.
    private static Dictionary<string,int> RankSignals(Dictionary<string,decimal> signals)
    {
        var ranks=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        var rank=0;
        foreach(var entry in signals.OrderByDescending(item=>item.Value))ranks[entry.Key]=++rank;
        return ranks;
    }

    // V3.10.4 shared match-key derivation for evidence attribution. Keys per candidate:
    //   1. the full name verbatim,
    //   2. the qualifier-stripped primary (text before a comma/parenthesis/dash - V2.6.1),
    //   3. the connective-tail core (text before " and " / " & ") - LLM names carry descriptive
    //      tails ("Danny K's Billiards and Sports Bar") that snippets shorten ("Danny K's
    //      Billiards"); a verbatim-only match starved such candidates of evidence hosts and the
    //      corpus-evidence floor then excluded genuinely attested venues.
    // Guards: every derived key must be >=4 chars and >=2 tokens (single-token cores are never
    // used as keys - too many trivial substring hits), and must differ from keys already taken.
    // Both CountDistinctSourceHosts and CountExclusiveSourceHosts use this SAME derivation so
    // mention counting and exclusive attribution stay consistent. Deterministic, zero LLM.
    private static string[] CandidateMatchKeys(string candidate)
    {
        var keys=new List<string>{candidate};
        void AddKey(string? key)
        {
            key=key?.Trim();
            if(string.IsNullOrEmpty(key)||key.Length<4)return;
            if(key.Split(' ',StringSplitOptions.RemoveEmptyEntries).Length<2&&!string.Equals(key,candidate,StringComparison.OrdinalIgnoreCase))
            {
                // Single-token cores only allowed via the V2.6.1 primary rule when long enough.
                if(key.Length<4)return;
            }
            if(!keys.Contains(key,StringComparer.OrdinalIgnoreCase))keys.Add(key);
        }
        AddKey(candidate.Split(',','(','\u2013','\u2014')[0]);
        foreach(var separator in new[]{" and "," & "})
        {
            var tailIndex=candidate.IndexOf(separator,StringComparison.OrdinalIgnoreCase);
            if(tailIndex>0)
            {
                var core=candidate[..tailIndex].Trim();
                if(core.Split(' ',StringSplitOptions.RemoveEmptyEntries).Length>=2)AddKey(core);
            }
        }
        return [..keys];
    }

    // V2.5 Independent Evidence Diversity: number of DISTINCT source hosts whose title or snippet
    // mentions the candidate. Deterministic and zero-LLM. One article claiming a candidate excels
    // across many dimensions is weaker support than independent sources agreeing.
    // V2.6.1 audit fix: LLM candidate names are often qualified ("Raleigh, North Carolina") while
    // snippets say "Raleigh" — a verbatim full-name match made distinctHosts=0 for nearly every
    // candidate, so evidence confidence collapsed to the single-source floor (a de-facto 70%
    // default). Match on the primary name (text before a comma/parenthesis/dash qualifier) too,
    // provided it is long enough to avoid trivial substring hits.
    // V3.10.4: key derivation extracted to CandidateMatchKeys (adds the connective-tail core).
    private static int CountDistinctSourceHosts(string candidate,IReadOnlyCollection<WideExternalKnowledgeSnippet> knowledge)
    {
        var keys=CandidateMatchKeys(candidate);
        var hosts=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var snippet in knowledge)
        {
            var matched=false;
            foreach(var key in keys)
                if(snippet.Title?.Contains(key,StringComparison.OrdinalIgnoreCase)==true
                    ||snippet.Snippet?.Contains(key,StringComparison.OrdinalIgnoreCase)==true){matched=true;break;}
            if(!matched)continue;
            var host=Uri.TryCreate(snippet.Url,UriKind.Absolute,out var uri)?uri.Host:snippet.Url??string.Empty;
            if(!string.IsNullOrWhiteSpace(host))hosts.Add(host);
        }
        return hosts.Count;
    }

    // V3.10 EEA - Exclusive Evidence Attribution: for each candidate, count the distinct evidence
    // hosts whose snippets mention THAT candidate and NO other pool candidate. Shared "listicle"
    // hosts naming everyone attest nothing about any single entity; hosts that discuss exactly one
    // candidate are genuine entity-specific evidence. Deterministic string matching over the
    // already-retrieved snippets - O(candidates x snippets), zero LLM. Matching mirrors
    // CountDistinctSourceHosts via the shared CandidateMatchKeys derivation so both signals
    // attribute the same mentions consistently.
    private static Dictionary<string,int> CountExclusiveSourceHosts(IReadOnlyCollection<string> candidates,IReadOnlyCollection<WideExternalKnowledgeSnippet> knowledge)
    {
        var keysByCandidate=candidates.ToDictionary(candidate=>candidate,CandidateMatchKeys,StringComparer.OrdinalIgnoreCase);
        // V3.6.1: a candidate whose name is contained in a LONGER sibling's name ("Rolling Hills" in
        // "Rolling Hills Estates") substring-matches every snippet naming only the sibling, wrongly
        // turning the sibling's genuinely exclusive snippets into "multiple-candidate" snippets.
        // Strip longer sibling names from the text before testing the shorter candidate so a match
        // requires a residual mention of the short form itself.
        var longerSiblingsByCandidate=candidates.ToDictionary(
            candidate=>candidate,
            candidate=>candidates.Where(other=>other.Length>candidate.Length&&other.Contains(candidate,StringComparison.OrdinalIgnoreCase)).ToArray(),
            StringComparer.OrdinalIgnoreCase);
        var exclusiveHosts=candidates.ToDictionary(candidate=>candidate,_=>new HashSet<string>(StringComparer.OrdinalIgnoreCase),StringComparer.OrdinalIgnoreCase);
        foreach(var snippet in knowledge)
        {
            var text=$"{snippet.Title} {snippet.Snippet}";
            if(string.IsNullOrWhiteSpace(text))continue;
            string? sole=null;
            var multiple=false;
            foreach(var(candidate,keys)in keysByCandidate)
            {
                var candidateText=text;
                foreach(var sibling in longerSiblingsByCandidate[candidate])
                    if(candidateText.Contains(sibling,StringComparison.OrdinalIgnoreCase))
                        candidateText=candidateText.Replace(sibling,string.Empty,StringComparison.OrdinalIgnoreCase);
                if(!keys.Any(key=>candidateText.Contains(key,StringComparison.OrdinalIgnoreCase)))continue;
                if(sole is not null&&!string.Equals(sole,candidate,StringComparison.OrdinalIgnoreCase)){multiple=true;break;}
                sole=candidate;
            }
            if(multiple||sole is null)continue;
            var host=Uri.TryCreate(snippet.Url,UriKind.Absolute,out var uri)?uri.Host:snippet.Url??string.Empty;
            if(!string.IsNullOrWhiteSpace(host))exclusiveHosts[sole].Add(host);
        }
        return exclusiveHosts.ToDictionary(entry=>entry.Key,entry=>entry.Value.Count,StringComparer.OrdinalIgnoreCase);
    }

    // V3.10 FD - Fragment Domination: a candidate whose canonical tokens form a STRICT SUBSET of
    // another pool candidate's tokens ("Research" vs "Research Triangle Park", "Income" vs "Realty
    // Income") is a name fragment, not an independent entity - UNLESS it has exclusive evidence of
    // its own (hosts discussing it and nothing else), which proves independent existence. Returns
    // the dominating candidate's name per dominated fragment. O(n^2) over the small candidate pool,
    // deterministic, zero LLM, no vocabulary.
    // V3.10.3: domination compares against the other candidate's QUALIFIER-INCLUSIVE full-name
    // tokens (FullNameTokens), not only its canonical core. A bare geographic/qualifier echo
    // ("Los Angeles" harvested from "Q's Billiard Club (Los Angeles)") was invisible to the
    // canonical check because CanonicalTokens strips parenthetical qualifiers. Full-name tokens
    // are a superset of canonical tokens, so every previously detected fragment is still detected;
    // the exclusive-evidence escape hatch is unchanged, so a genuinely independent entity with
    // its own exclusive hosts is never dominated.
    private static Dictionary<string,string> FindDominatedFragments(IReadOnlyCollection<string> candidates,IReadOnlyDictionary<string,int> exclusiveHostCounts,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge)
    {
        var tokenSetsByCandidate=candidates.ToDictionary(candidate=>candidate,
            candidate=>CanonicalTokens(candidate).Select(token=>token.ToLowerInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        var tokensByCandidate=candidates.ToDictionary(candidate=>candidate,
            candidate=>CanonicalTokens(candidate).Select(token=>token.ToLowerInvariant()).ToArray(),
            StringComparer.OrdinalIgnoreCase);
        var fullTokenSetsByCandidate=candidates.ToDictionary(candidate=>candidate,
            candidate=>FullNameTokens(candidate).Select(token=>token.ToLowerInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        var fullTokensByCandidate=candidates.ToDictionary(candidate=>candidate,
            candidate=>FullNameTokens(candidate).Select(token=>token.ToLowerInvariant()).ToArray(),
            StringComparer.OrdinalIgnoreCase);
        // V3.12 FD hardening: a candidate is a name fragment only when a LONGER, SINGLE-ENTITY sibling
        // strictly contains it AND the candidate is never attested on its own in the corpus. Two prior
        // defects over-pruned real entities on near-ties: (1) invalid conjunction/composite artifacts
        // ("Manhattan Beach and Redondo Beach", "Hawthorne and Lawndale") were allowed to dominate the
        // atomic entities they merely list, and (2) genuinely independent shorter entities ("Torrance"
        // vs "Old Torrance", "Redondo Beach" vs "North Redondo Beach") were treated as truncations even
        // though the corpus discusses them on their own. Both are corrected below.
        var dominated=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var(candidate,tokens)in tokenSetsByCandidate)
        {
            if(tokens.Count==0||exclusiveHostCounts.GetValueOrDefault(candidate)>0)continue;
            // Real entities that appear in the corpus independent of any longer sibling name are never
            // fragments, even when their tokens are a subset of a longer sibling's tokens.
            var longerSiblings=candidates.Where(other=>!string.Equals(other,candidate,StringComparison.OrdinalIgnoreCase)
                &&FullNameTokens(other).Length>FullNameTokens(candidate).Length
                &&other.Contains(candidate,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(HasIndependentCorpusMention(candidate,longerSiblings,externalKnowledge))continue;
            foreach(var(other,otherTokens)in fullTokenSetsByCandidate)
            {
                if(string.Equals(candidate,other,StringComparison.OrdinalIgnoreCase))continue;
                // A conjunction/composite artifact lists multiple entities; it is itself invalid and must
                // never dominate one of the atomic entities it enumerates.
                if(IsCompositeCandidateName(other))continue;
                if(otherTokens.Count>tokens.Count&&tokens.All(otherTokens.Contains)
                    &&(tokens.Count==1||IsContiguousTokenSubsequence(tokensByCandidate[candidate],fullTokensByCandidate[other])))
                {
                    dominated[candidate]=other;
                    break;
                }
            }
        }
        return dominated;
    }

    // A candidate name that enumerates multiple entities via a connective ("and"/"&") or comma is a
    // composite artifact, not a single named entity. It is separately excluded by the constraint engine
    // and must never act as a fragment dominator over the atomic entities it lists.
    private static bool IsCompositeCandidateName(string name)=>
        name.Contains(" and ",StringComparison.OrdinalIgnoreCase)
        ||name.Contains(" & ",StringComparison.OrdinalIgnoreCase)
        ||name.Contains(',');

    // True when the candidate's own name is attested by at least one corpus host in a context that is
    // NOT explained by a longer sibling name. Longer sibling names are stripped from each snippet before
    // testing, so "Torrance" must appear outside "Old Torrance" and "Redondo Beach" outside "North
    // Redondo Beach" to count. Pure truncations ("Redondo", "Rolling Hills") that only ever appear as a
    // substring of a longer name yield no residual mention and remain prunable.
    private static bool HasIndependentCorpusMention(string candidate,IReadOnlyCollection<string> longerSiblings,IReadOnlyCollection<WideExternalKnowledgeSnippet> knowledge)
    {
        var keys=CandidateMatchKeys(candidate);
        foreach(var snippet in knowledge)
        {
            var text=$"{snippet.Title} {snippet.Snippet}";
            if(string.IsNullOrWhiteSpace(text))continue;
            foreach(var sibling in longerSiblings)
                if(text.Contains(sibling,StringComparison.OrdinalIgnoreCase))
                    text=text.Replace(sibling,string.Empty,StringComparison.OrdinalIgnoreCase);
            if(keys.Any(key=>text.Contains(key,StringComparison.OrdinalIgnoreCase)))return true;
        }
        return false;
    }

    private static bool IsContiguousTokenSubsequence(string[] shorter,string[] longer)
    {
        if(shorter.Length==0||shorter.Length>longer.Length)return false;
        for(var start=0;start<=longer.Length-shorter.Length;start++)
        {
            var matches=true;
            for(var index=0;index<shorter.Length;index++)
            {
                if(string.Equals(shorter[index],longer[start+index],StringComparison.OrdinalIgnoreCase))continue;
                matches=false;
                break;
            }
            if(matches)return true;
        }
        return false;
    }

    // V2.4 Early Candidate Harvest: deterministic, zero-LLM extraction of candidate names from external
    // result sets. A candidate is a capitalized proper-noun phrase that appears in at least two DISTINCT
    // snippets. Venue/list pages often include names with apostrophes, ampersands, and business suffixes
    // ("Q's Billiard Club", "Danny K's Billiards & Sports Bar"); keep those concrete names so the
    // mini interpretive pass cannot starve the competition with category placeholders.
    // A legal-authority SOURCE snippet is one retrieved from an official authority provider (statute,
    // case, regulation) — it carries SourceProvider=OFFICIAL_AUTHORITY and/or an AuthorityKind. Such a
    // snippet is EVIDENCE, not a competing outcome, so it must be kept out of candidate harvesting.
    private static bool IsLegalAuthoritySourceSnippet(WideExternalKnowledgeSnippet snippet)
        =>string.Equals(snippet.SourceProvider,"OFFICIAL_AUTHORITY",StringComparison.OrdinalIgnoreCase)
          ||!string.IsNullOrWhiteSpace(snippet.AuthorityKind);

    private static IReadOnlyCollection<string> HarvestCandidateNames(IReadOnlyCollection<WideExternalKnowledgeSnippet> knowledge)
    {
        // A legal-authority SOURCE object (an official statute/case retrieved through the mandatory
        // identity gate) is EVIDENCE, never a competing outcome candidate. Harvesting proper-noun phrases
        // from its title/body would inject the source's own name (e.g. "Cal Civ Code") into the candidate
        // pool as a pseudo-outcome. Exclude those source snippets so a source can never cross into outcome
        // normalization; only genuine web/knowledge snippets contribute candidate names.
        knowledge=knowledge.Where(snippet=>!IsLegalAuthoritySourceSnippet(snippet)).ToArray();
        if(knowledge.Count<2)return [];
        var occurrences=new Dictionary<string,HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        // V3.11 Common-Word Corpus Evidence: Title-Case headlines capitalize EVERY word, so the
        // sentence-start heuristic below cannot catch single common-English tokens harvested from
        // titles ("Safe", "Median", "Great", "Stars"). A real proper noun essentially never appears
        // lowercase in the same corpus; any single-token name whose lowercase form is also observed
        // mid-text is a common word, not a competing entity — deterministically rejected here so it
        // never inflates the candidate pool, the entropy basis, or the matrix prompt.
        var lowercaseCorpusTokens=new HashSet<string>(StringComparer.Ordinal);
        var index=0;
        foreach(var snippet in knowledge)
        {
            index++;
            var text=$"{snippet.Title}. {snippet.Snippet}";
            foreach(var raw in text.Split([' ','\t','\n','\r'],StringSplitOptions.RemoveEmptyEntries))
            {
                var token=raw.Trim('.',',',';',':','!','?','(',')','[',']','"','\'','\u2019','\u201C','\u201D','\u2014','-','\u00B7');
                if(token.Length>1&&char.IsLower(token[0]))lowercaseCorpusTokens.Add(token.ToLowerInvariant());
            }
            foreach(var phrase in ExtractProperPhrases(text))
            {
                if(!occurrences.TryGetValue(phrase,out var set))occurrences[phrase]=set=[];
                set.Add(index);
            }
        }
        // Cross-source repetition: a real candidate is named by at least two distinct snippets.
        return occurrences.Where(entry=>entry.Value.Count>=2&&!IsCommonWordPseudoCandidate(entry.Key,lowercaseCorpusTokens))
            .OrderByDescending(entry=>entry.Value.Count)
            .Take(100)
            .Select(entry=>entry.Key)
            .ToArray();
    }

    // V3.11: single-token pseudo-candidate rejection backed by corpus evidence. Possessive
    // fragments ("LA's") are references to another entity, never candidates themselves; a token
    // that the corpus also uses lowercase is common English vocabulary, not a proper noun.
    private static bool IsCommonWordPseudoCandidate(string name,HashSet<string> lowercaseCorpusTokens)
    {
        var words=name.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(words.Length!=1)return false;
        var word=words[0];
        if(word.EndsWith("'s",StringComparison.OrdinalIgnoreCase)||word.EndsWith("\u2019s",StringComparison.OrdinalIgnoreCase))return true;
        return lowercaseCorpusTokens.Contains(word.ToLowerInvariant());
    }

    private static IEnumerable<string> ExtractProperPhrases(string text)
    {
        var tokens=text.Split([' ','\t','\n','\r'],StringSplitOptions.RemoveEmptyEntries);
        var current=new List<string>();
        // A SINGLE capitalized word that only starts a sentence carries no proper-noun
        // signal ("Every table is...", "Relax with friends...", "All ages welcome...") - the same
        // signal. Single-word phrases that began at a sentence start are discarded; a real single-word entity is also mentioned mid-text
        // in the corpus and is harvested from there. Multi-word runs ("On Cue Billiards is...")
        // keep their sentence-start occurrences - common words never chain into Title Case runs.
        var currentStartsSentence=false;
        var atSentenceStart=true;
        foreach(var raw in tokens)
        {
            var word=raw.Trim('.',',',';',':','!','?','(',')','[',']','"','\'','’','“','”','—','-','·');
            var isConnector=word is "&" or "and";
            var isProper=word.Length>1&&char.IsUpper(word[0])&&word.Skip(1).All(c=>char.IsLetter(c)||c=='\''||c=='’'||char.IsDigit(c)||c=='&');
            if(isProper||(isConnector&&current.Count>0))
            {
                if(current.Count==0)currentStartsSentence=atSentenceStart;
                current.Add(word);
                if(current.Count==6)
                {
                    yield return string.Join(' ',current);
                    current.Clear();
                }
            }
            else
            {
                if(current.Count>1||(current.Count==1&&!currentStartsSentence))yield return string.Join(' ',current);
                current.Clear();
            }
            atSentenceStart=raw.EndsWith('.')||raw.EndsWith('!')||raw.EndsWith('?');
        }
        if(current.Count>1||(current.Count==1&&!currentStartsSentence))yield return string.Join(' ',current);
    }

    // V3.5 enumeration seeding: one cheap LLM call naming concrete candidates. Enumeration is the one
    // task mini-tier models do reliably; output is untrusted and every seed faces the deterministic
    // filters and evidence gates downstream. Fail-soft: any failure returns an empty list.
    private async Task<IReadOnlyCollection<string>> EnumerateCandidateSeedsAsync(WideSearchRequest request,WideConfiguration configuration,WideQueryContract? queryContract,CancellationToken cancellationToken)
    {
        try
        {
            var contractContext=queryContract is null?"(none)":$"answerKind: {queryContract.AnswerKind}; candidateKind: {queryContract.CandidateKind}; entityType: {queryContract.EntityType}; ranking: {queryContract.RankingConcept}; hard constraints: {string.Join("; ",queryContract.HardConstraints)}";
            var userPrompt=$"Question: {request.Query}\nQuery contract: {contractContext}{BuildCandidateEnumerationDecisionHint()}{BuildMatterContextSection()}";
            VerifyMatterPrompt(userPrompt,"WIDE_CANDIDATE_ENUMERATION");
            var result=await aiProviderRouter.GenerateAsync(request.TenantId,"INTELLIGENCE_WIDE_INFORMATION_VALUE",
                await GetWideSystemPromptAsync(request,IntelligencePromptCodes.WideCandidateEnumeration,cancellationToken),
                userPrompt,
                CandidateEnumerationSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"WIDE_CANDIDATE_ENUMERATION",null,request.CorrelationId,"Intelligent Search Wide"),MechanicalModel(configuration,request),cancellationToken);
            var proposal=JsonSerializer.Deserialize<WideCandidateEnumerationProposal>(result.Content,JsonOptions);
            return proposal?.Candidates?.Where(name=>!string.IsNullOrWhiteSpace(name)).Select(name=>name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()??[];
        }
        catch(Exception)when(!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
    }

    private sealed record WideCandidateEnumerationProposal(IReadOnlyList<string>? Candidates);

    // V3.20 Legal authority proposal: one fail-soft LLM call names the primary authorities most likely
    // to govern the legal question so they can be fed back into retrieval as LEADS. This closes the gap
    // where retrieval only ever saw citations already present in branch text or resolved by the DB concept
    // map - a branch that names no citation and is not covered by the concept map otherwise retrieves
    // nothing. The proposed authorities are UNTRUSTED: each is converted to a LegalAuthorityReference and
    // routed through the SAME mandatory identity + proposition-support admission gates in RetrieveStampedAsync,
    // so a hallucinated authority simply fails verification and never becomes evidence. Runs only in the
    // legal context. Fail-soft: any provider/parse failure returns an empty list and the pipeline is unchanged.
    private async Task<IReadOnlyList<ProposedLegalAuthority>> ProposeLegalAuthoritiesAsync(WideSearchRequest request,WideConfiguration configuration,WideQueryContract? queryContract,CancellationToken cancellationToken)
    {
        try
        {
            var contractContext=queryContract is null?"(none)":$"answerKind: {queryContract.AnswerKind}; entityType: {queryContract.EntityType}; ranking: {queryContract.RankingConcept}; hard constraints: {string.Join("; ",queryContract.HardConstraints)}";
            // Ground the authority proposal in the SELECTED MATTER CONTEXT (subtype, incident type, governing
            // law, posture, alleged facts, evidence inventory). Without it this stage saw only the matter TITLE
            // plus the query contract and collapsed to generic practice-area authorities (e.g. a premises-
            // liability "falling object" California slip-and-fall proposed the same boilerplate "Personal
            // Injury" cites). The candidate-enumeration stage already appends this block; mirroring it here lets
            // the proposed LEADS reflect the real factors. The proposals remain UNTRUSTED and still clear the
            // mandatory identity + proposition-support gates in retrieval, so richer context never relaxes
            // verification — it only aims retrieval at the authorities the matter actually implicates.
            var userPrompt=$"Question: {request.Query}\nQuery contract: {contractContext}{BuildAuthorityRetrievalAxes()}{BuildMatterContextSection()}";
            VerifyMatterPrompt(userPrompt,"WIDE_LEGAL_AUTHORITY_PROPOSAL");
            var result=await aiProviderRouter.GenerateAsync(request.TenantId,"INTELLIGENCE_WIDE_INFORMATION_VALUE",
                await GetWideSystemPromptAsync(request,IntelligencePromptCodes.WideLegalAuthorityProposal,cancellationToken),
                userPrompt,
                LegalAuthorityProposalSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"WIDE_LEGAL_AUTHORITY_PROPOSAL",null,request.CorrelationId,"Intelligent Search Wide"),MechanicalModel(configuration,request),cancellationToken);
            var proposal=JsonSerializer.Deserialize<WideLegalAuthorityProposal>(result.Content,JsonOptions);
            if(proposal?.Authorities is null)return [];
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var authorities=new List<ProposedLegalAuthority>();
            foreach(var proposed in proposal.Authorities)
            {
                var reference=BuildProposedAuthorityReference(proposed);
                if(reference is not{}authority)continue;
                if(!seen.Add(authority.Query))continue;
                authorities.Add(new ProposedLegalAuthority(authority,NormalizeQuery(proposed.Name!),authority.Kind.ToString(),NormalizeQuery(proposed.Relevance??string.Empty)));
                if(authorities.Count>=8)break;
            }
            return authorities;
        }
        catch(Exception)when(!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
    }

    // Converts a single LLM-proposed authority into a verifiable LegalAuthorityReference. The name is
    // re-classified with the SAME deterministic regexes used for branch-cited authorities so it routes to
    // the correct source and derives the SAME distinctive verification tokens the identity gate requires.
    // A proposal that yields no distinctive tokens is dropped (it could never be verified), which prevents
    // a vague doctrine name from ever entering retrieval as a spurious lead.
    private static LegalAuthorityReference? BuildProposedAuthorityReference(WideLegalAuthorityProposalItem proposed)
    {
        if(string.IsNullOrWhiteSpace(proposed.Name))return null;
        var name=NormalizeQuery(proposed.Name);
        if(name.Length<3)return null;
        var caseMatch=LegalCaseCitationRegex.Match(name);
        if(caseMatch.Success)
        {
            var tokens=CaseVerificationTokens(caseMatch.Value);
            return tokens.Count==0?null:new(NormalizeQuery(caseMatch.Value),LegalAuthorityKind.Case,tokens);
        }
        var statuteMatch=LegalStatuteCitationRegex.Match(name);
        if(statuteMatch.Success)
        {
            var tokens=CitationVerificationTokens(statuteMatch.Value);
            return tokens.Count==0?null:new(NormalizeQuery(statuteMatch.Value),LegalAuthorityKind.Statute,tokens);
        }
        // California state statutes (e.g. "California Code of Civil Procedure section 377.60") are NOT
        // captured by the federal U.S.C./Public-Law regex, so without this branch an LLM-proposed CA
        // citation would fall through to the weak generic fallback and route as Any. Classifying it with
        // the SAME California regex used for branch-cited authorities routes it as a Statute to the seeded
        // CALIFORNIA authority-source descriptors and derives the distinctive section tokens the identity
        // gate needs to VERIFY it.
        var californiaMatch=LegalCaliforniaStatuteCitationRegex.Match(name);
        if(californiaMatch.Success)
        {
            var tokens=CitationVerificationTokens(californiaMatch.Value);
            return tokens.Count==0?null:new(NormalizeQuery(californiaMatch.Value),LegalAuthorityKind.Statute,tokens);
        }
        var regulationMatch=LegalRegulationCitationRegex.Match(name);
        if(regulationMatch.Success)
        {
            var tokens=CitationVerificationTokens(regulationMatch.Value);
            return tokens.Count==0?null:new(NormalizeQuery(regulationMatch.Value),LegalAuthorityKind.Regulation,tokens);
        }
        // The declared kind is a fallback when the name is a citation the regexes don't capture verbatim
        // (rare formatting). Only accept it when distinctive numeric/name tokens exist so the identity gate
        // can still verify it; otherwise drop the lead.
        var kind=Enum.TryParse<LegalAuthorityKind>(proposed.Kind,ignoreCase:true,out var parsed)?parsed:LegalAuthorityKind.Any;
        var fallbackTokens=kind==LegalAuthorityKind.Case?CaseVerificationTokens(name):CitationVerificationTokens(name);
        return fallbackTokens.Count==0?null:new(name,kind==LegalAuthorityKind.Any?LegalAuthorityKind.Statute:kind,fallbackTokens);
    }

    private sealed record WideLegalAuthorityProposalItem(string? Name,string? Kind,string? Relevance);
    private sealed record WideLegalAuthorityProposal(IReadOnlyList<WideLegalAuthorityProposalItem>? Authorities);

    // V3.20: pairs the verifiable retrieval lead (Reference) with the model's display metadata so the same
    // proposal can BOTH drive retrieval AND be surfaced in the distinctly-labeled, non-evidence UI panel.
    private readonly record struct ProposedLegalAuthority(LegalAuthorityReference Reference,string Name,string Kind,string Relevance);

    private const string LegalAuthorityProposalSchema="""
{
  "type": "object",
  "properties": {
    "authorities": {
      "type": "array",
      "maxItems": 10,
      "items": {
        "type": "object",
        "properties": {
          "name": { "type": "string" },
          "kind": { "type": "string", "enum": ["CASE", "STATUTE", "REGULATION"] },
          "relevance": { "type": "string" }
        },
        "required": ["name", "kind"],
        "additionalProperties": false
      }
    }
  },
  "required": ["authorities"],
  "additionalProperties": false
}
""";

    // Phase 2a Challenge-the-Winner (WATCH MODE): one adversarial LLM assessment that argues AGAINST
    // the current leader using only the already-retrieved evidence — no new retrieval calls. Fail-soft:
    // any provider/parse failure returns null and the run proceeds exactly as before.
    private async Task<WideChallengeOutcomeDto?> ChallengeWinnerAndPersistAsync(WideSearchRequest request,WideConfiguration configuration,Guid executionId,WideCandidateDto leader,WideCandidateDto runnerUp,decimal margin,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,CancellationToken cancellationToken)
    {
        var challengeOutcome=await ChallengeWinnerAsync(request,configuration,executionId,leader,runnerUp,margin,externalKnowledge,cancellationToken);
        if(challengeOutcome is not null)
        {
            try{await wideRepository.UpdateWideExecutionChallengeOutcomeAsync(request.TenantId,request.UserId,executionId,JsonSerializer.Serialize(challengeOutcome,JsonOptions),cancellationToken);}
            catch{/* audit only; never blocks the answer */}
        }
        return challengeOutcome;
    }

    private async Task<WideChallengeOutcomeDto?> ChallengeWinnerAsync(WideSearchRequest request,WideConfiguration configuration,Guid executionId,WideCandidateDto leader,WideCandidateDto runnerUp,decimal margin,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,CancellationToken cancellationToken)
    {
        try
        {
            var leaderScores=string.Join("; ",leader.BranchScores.Select(score=>$"{score.BranchDisplayName}: {score.EvidenceScore:0.00}"));
            var runnerUpScores=string.Join("; ",runnerUp.BranchScores.Select(score=>$"{score.BranchDisplayName}: {score.EvidenceScore:0.00}"));
            var evidenceContext=string.Join('\n',externalKnowledge.Take(12).Select((snippet,index)=>$"[{index+1}] {snippet.Title}: {snippet.Snippet}"));
            var result=await aiProviderRouter.GenerateAsync(request.TenantId,"INTELLIGENCE_WIDE_INFORMATION_VALUE",
                await GetWideSystemPromptAsync(request,IntelligencePromptCodes.WideChallengeRound,cancellationToken),
                $"Question: {request.Query}\nLeader: {leader.DisplayName} (composite {leader.CompositeScore:0.00}; dimensions: {leaderScores})\nRunner-up: {runnerUp.DisplayName} (composite {runnerUp.CompositeScore:0.00}; dimensions: {runnerUpScores})\nMargin: {margin:0.00}\nEvidence:\n{evidenceContext}",
                ChallengeVerdictSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"WIDE_CHALLENGE_ROUND",executionId,request.CorrelationId,"Intelligent Search Wide"),MechanicalModel(configuration,request),cancellationToken);
            var proposal=JsonSerializer.Deserialize<WideChallengeVerdictProposal>(result.Content,JsonOptions);
            if(proposal is null||string.IsNullOrWhiteSpace(proposal.VerdictCode))return null;
            var verdict=proposal.VerdictCode.Trim().ToUpperInvariant() switch
            {
                WideChallengeVerdicts.Weakened=>WideChallengeVerdicts.Weakened,
                WideChallengeVerdicts.OverturnSuggested=>WideChallengeVerdicts.OverturnSuggested,
                _=>WideChallengeVerdicts.Upheld
            };
            return new(leader.DisplayName,runnerUp.DisplayName,margin,verdict,proposal.Rationale?.Trim()??string.Empty,
                verdict==WideChallengeVerdicts.OverturnSuggested?runnerUp.DisplayName:null);
        }
        catch(Exception)when(!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private sealed record WideChallengeVerdictProposal(string? VerdictCode,string? Rationale);

    private const string ChallengeVerdictSchema="""
{
  "type": "object",
  "properties": {
    "verdictCode": { "type": "string", "enum": ["UPHELD", "WEAKENED", "OVERTURN_SUGGESTED"] },
    "rationale": { "type": "string" }
  },
  "required": ["verdictCode", "rationale"],
  "additionalProperties": false
}
""";

    private const string CandidateEnumerationSchema="""
{
  "type": "object",
  "properties": {
    "candidates": {
      "type": "array",
      "maxItems": 20,
      "items": { "type": "string" }
    }
  },
  "required": ["candidates"],
  "additionalProperties": false
}
""";

    // V3.5 seed verification retrieval: a few short comparative queries covering the seed batch so
    // legitimate seeds can accumulate the multi-host evidence support the admission gates require.
    // Batched (4 seeds per query, max 5 queries) to bound provider cost. Fail-soft per query.
    private async Task<IReadOnlyCollection<WideExternalKnowledgeSnippet>> GatherSeedVerificationKnowledgeAsync(WideSearchRequest request,Guid executionId,IReadOnlyCollection<string> seeds,CancellationToken cancellationToken)
    {
        try
        {
            var isLegalContext=string.Equals(request.ContextCode?.Trim(),WideSearchContexts.Legal,StringComparison.OrdinalIgnoreCase);
            // Candidate verification grounding must use the SAME context source as branch grounding:
            // LEGAL routes through the legal retrievers, everything else uses the general web provider.
            int maximumSnippets,cacheHours;
            Func<string,CancellationToken,Task<IReadOnlyCollection<WideExternalKnowledgeSnippet>>> retrieve;
            if(isLegalContext)
            {
                var legalConfiguration=await wideRepository.GetLegalGroundingConfigurationAsync(request.TenantId,cancellationToken);
                if(!legalConfiguration.Enabled)return [];
                maximumSnippets=legalConfiguration.MaximumSnippetsPerQuery;
                cacheHours=legalConfiguration.CacheHours;
                retrieve=(query,token)=>legalRetriever.SearchAsync(query,legalConfiguration,LegalAuthorityKind.Any,token);
            }
            else
            {
                var configuration=await wideRepository.GetExternalGroundingConfigurationAsync(request.TenantId,cancellationToken);
                if(!configuration.Enabled||string.IsNullOrWhiteSpace(configuration.ApiKey))return [];
                maximumSnippets=configuration.MaximumSnippetsPerQuery;
                cacheHours=configuration.CacheHours;
                retrieve=(query,token)=>externalKnowledgeProvider.SearchAsync(query,configuration,token);
            }
            var notBeforeUtc=DateTime.UtcNow.AddHours(-cacheHours);
            // Matter governing-law sovereign for the deterministic evidence-scope gate (legal path only).
            // A snippet naming a DIFFERENT US-state sovereign than the matter is out of scope and must not
            // be admitted, mirroring the branch-grounding gate so no legal admission path bypasses it.
            var targetSovereign=isLegalContext
                ?ResolveMatterTargetSovereign(request.Query)
                :null;
            var topic=BuildCandidateSeekingQuery(request.Query,string.Empty);
            var batches=seeds.Chunk(4).Take(5).ToArray();
            var collected=new List<WideExternalKnowledgeSnippet>();
            foreach(var batch in batches)
            {
                try
                {
                    var query=NormalizeQuery($"{string.Join(" vs ",batch)} {topic} comparison").ToLowerInvariant();
                    var cached=await wideRepository.GetCachedExternalKnowledgeAsync(request.TenantId,query,notBeforeUtc,cancellationToken);
                    if(cached.Count>0){collected.AddRange(FilterScopeEligible(cached,targetSovereign).Take(maximumSnippets));continue;}
                    var retrieved=await retrieve(query,cancellationToken);
                    if(retrieved.Count==0)continue;
                    var eligible=FilterScopeEligible(retrieved,targetSovereign);
                    if(eligible.Count==0)continue;
                    await wideRepository.SaveExternalKnowledgeAsync(request.TenantId,request.UserId,query,eligible,executionId,cancellationToken);
                    collected.AddRange(eligible);
                }
                catch(Exception)when(!cancellationToken.IsCancellationRequested){/* one failed batch never blocks the rest */}
            }
            return collected;
        }
        catch(Exception)when(!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
    }

    // One BATCHED call estimates information value for all eligible branches, including falsifiable
    // candidate ranking-change predictions POLOXI can later verify. Fail-soft: returns null on any failure.
    private async Task<WideInformationValueProposal?> EstimateInformationValueAsync(WideSearchRequest request,WideConfiguration configuration,IReadOnlyCollection<WideBranchRecord> eligible,WideEntropyResult entropy,WideQueryContract? queryContract,string? contestedPair,CancellationToken cancellationToken)
    {
        try
        {
            // Payload content shaping: this is a BATCHED call whose schema requires a free-text rationale
            // and up to 8 ranking-change predictions PER TARGET. Unbounded, a reasoning model generates
            // 12 essays + up to 96 prediction objects in one strict-JSON completion, and every output
            // token amplifies hidden reasoning latency (observed as the multi-minute silent stall on this
            // stage). The target list is clamped to the schema's 12-item ceiling (highest-uncertainty
            // branches first so the clamp never drops the branches the round exists to resolve), and the
            // prompt now demands terse rationales and only material predictions.
            var clamped=eligible.Count<=12?eligible:eligible.OrderByDescending(branch=>1m-branch.PoloxiConfidence).ThenBy(branch=>branch.EvidenceCount).Take(12).ToArray();
            var branchContext=string.Join('\n',clamped.Select(branch=>$"- branchCode: {branch.BranchCode} | name: {branch.DisplayName} | interpretation: {Truncate(branch.Interpretation,200)} | state: {branch.BranchStateCode} | poloxiConfidence: {branch.PoloxiConfidence:F2} | evidenceSupport: {branch.EvidenceSupport:F2} | evidenceCount: {branch.EvidenceCount}"));
            var contractContext=queryContract is null?"(none)":$"entityType: {queryContract.EntityType}; ranking: {queryContract.RankingConcept}; hard constraints: {string.Join("; ",queryContract.HardConstraints)}";
            var result=await aiProviderRouter.GenerateAsync(request.TenantId,"INTELLIGENCE_WIDE_INFORMATION_VALUE",
                await GetWideSystemPromptAsync(request,IntelligencePromptCodes.WideInformationValue,cancellationToken),
                $"Question: {request.Query}\nQuery contract: {contractContext}\nCurrent normalized uncertainty (0=resolved, 1=maximal): {entropy.NormalizedEntropy:F2}\nUnresolved bottleneck: {contestedPair??"(no contested pair yet — candidate signals are not established)"}\nBranches:\n{branchContext}\nOutput requirements: keep each rationale to ONE short sentence (at most 15 words). Include predictedRankingChanges only when the direction is clearly implied by the branch context (at most 2 per target; an empty array is the correct answer when no change is implied). Do not restate branch names or interpretations in rationales.",
                InformationValueSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"WIDE_INFORMATION_VALUE",null,request.CorrelationId,"Intelligent Search Wide"),MechanicalModel(configuration,request),cancellationToken);
            return JsonSerializer.Deserialize<WideInformationValueProposal>(result.Content,JsonOptions);
        }
        catch(Exception)when(!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    // Phase 1 (VNext): deterministic contested-pair description — the current leader vs runner-up over
    // the frozen candidate basis and their margin. Reuses the existing mention-weighted candidate
    // signals; prompt-context only, no effect on any scoring or narrowing path.
    private static string? DescribeContestedPair(IReadOnlyCollection<string> candidateNames,IReadOnlyCollection<PoloxiEvidenceDto> evidence,IReadOnlyCollection<WideExternalKnowledgeSnippet> knowledge)
    {
        if(candidateNames.Count<2)return null;
        var top=ComputeCandidateSignals(candidateNames,evidence,knowledge).OrderByDescending(item=>item.Value).Take(2).ToArray();
        if(top.Length<2||top[0].Value<=0m)return null;
        var margin=top[0].Value-top[1].Value;
        return $"the current leader is \"{top[0].Key}\" (signal {top[0].Value:F2}) vs runner-up \"{top[1].Key}\" (signal {top[1].Value:F2}), separated by {margin:F2} — evidence that best separates these two is the most valuable.";
    }
    // never invented by the LLM. Bounded Consensus Fallback combines enterprise and external signals:
    // enterprise evidence wins clear support conflicts, corroborated sources use the stronger support,
    // external-only support is discounted, and unsupported branches score 0.
    private static decimal ComputeEvidenceSupport(WideBranchRecord branch,IReadOnlyCollection<PoloxiEvidenceDto> evidence,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,WideConfiguration configuration)
    {
        var enterpriseCount=evidence.Count(item=>item.HierarchyBranchId==branch.WideBranchId);
        // Saturating enterprise contribution (DB-calibrated; see migration 0163): 1 item = base, ceiling caps growth.
        var enterpriseSupport=enterpriseCount==0?0m:Math.Min(configuration.EnterpriseSupportCeiling,configuration.EnterpriseSupportBase+configuration.EnterpriseSupportIncrement*(enterpriseCount-1));
        // External snippets attribute to a branch via explicit BranchId (stable, deterministic). Legacy
        // rows and general-web snippets have no BranchId and fall back to the query-substring convention.
        var attributed=externalKnowledge.Where(snippet=>snippet.BranchId==branch.WideBranchId||(snippet.BranchId is null&&snippet.Query.Contains(branch.DisplayName,StringComparison.OrdinalIgnoreCase)));
        // Legal evidence gate: UNVERIFIED snippets (failed authority identity) never contribute. For
        // verified legal snippets, weight the relevance by the deterministic proposition-support score so
        // a source that merely names the authority contributes less than one that discusses the branch
        // claim. Non-legal snippets (no PropositionSupportStatus) keep their raw provider score.
        var matchedSnippets=attributed
            .Where(snippet=>!string.Equals(snippet.PropositionSupportStatus,PropositionStatusUnverified,StringComparison.Ordinal))
            .Select(snippet=>ComputeSnippetRelevance(snippet,configuration))
            .ToArray();
        var externalSupport=matchedSnippets.Length==0?0m:Math.Clamp(matchedSnippets.Max(),0,1)*Math.Min(1m,configuration.ExternalSupportBase+configuration.ExternalSupportIncrement*matchedSnippets.Length);
        return ResolveBoundedConsensusEvidenceSupport(enterpriseSupport,externalSupport,configuration);
    }

    // V3.19 Graded evidence relevance in [0,1] for a single admitted snippet. Distinguishes retrieved,
    // relevant, supporting, and verified/authoritative evidence instead of treating support as binary.
    // Non-legal (web) snippets have no PropositionSupportStatus and keep their real provider Score.
    // Legal snippets carry Score==0 from the retrievers (CourtListener/GovInfo/eCFR/Cornell return no
    // provider relevance score), so a graded deterministic relevance is synthesized here from three
    // signals that all still passed the mandatory identity gate upstream:
    //   1) a retrieval floor (the source was actually retrieved and identity-verified),
    //   2) proposition support (how much the source text discusses the branch claim), and
    //   3) an authoritative bonus for statutes/regulations over case law.
    // Irrelevant-but-named sources land near the floor; on-point authorities approach 1. This never
    // lowers the identity/support admission gates - it only weights an already-admitted snippet.
    private static decimal ComputeSnippetRelevance(WideExternalKnowledgeSnippet snippet,WideConfiguration configuration)
    {
        // Non-legal snippet: preserve the original provider-score behavior exactly.
        if(snippet.PropositionSupportStatus is null)
            return Math.Clamp(snippet.Score,0,1);
        // Legal snippet: blend the retrieval floor with proposition support, then promote authoritative
        // sources. If a provider ever does supply a real score, honor it as an additional lower bound.
        var floor=Math.Clamp(configuration.LegalRetrievalRelevanceFloor,0,1);
        var supportFloor=Math.Clamp(configuration.LegalSupportFloor,0,1);
        var support=Math.Clamp(snippet.PropositionSupportScore,0,1);
        // Graded blend: base retrieval floor plus the remaining headroom scaled by proposition support,
        // but never below a minimum admitted-legal floor so a verified authority always counts as evidence.
        var relevance=Math.Max(supportFloor,floor+(1m-floor)*support);
        if(IsAuthoritativeLegalSource(snippet.AuthorityKind))
            relevance+=Math.Clamp(configuration.AuthoritativeSourceBonus,0,1);
        return Math.Clamp(Math.Max(relevance,Math.Clamp(snippet.Score,0,1)),0,1);
    }

    // Authoritative primary law (statutes / regulations) outranks persuasive case-law snippets for
    // grounding weight. AuthorityKind is stamped from the extracted/resolved authority during retrieval.
    private static bool IsAuthoritativeLegalSource(string? authorityKind)=>
        string.Equals(authorityKind,nameof(LegalAuthorityKind.Statute),StringComparison.OrdinalIgnoreCase)||
        string.Equals(authorityKind,nameof(LegalAuthorityKind.Regulation),StringComparison.OrdinalIgnoreCase);

    // V3.19 Count the ADMITTED external evidence attributed to a branch, using the SAME attribution and
    // admission rules as ComputeEvidenceSupport: explicit BranchId (or legacy query-substring), excluding
    // UNVERIFIED snippets that failed the identity gate. This is what reconnects the UI "External Sources"
    // count to the credited internal evidence count without counting merely-retrieved sources.
    private static int CountAdmittedExternalEvidence(WideBranchRecord branch,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge)=>
        externalKnowledge.Count(snippet=>
            (snippet.BranchId==branch.WideBranchId||(snippet.BranchId is null&&snippet.Query.Contains(branch.DisplayName,StringComparison.OrdinalIgnoreCase)))
            &&!string.Equals(snippet.PropositionSupportStatus,PropositionStatusUnverified,StringComparison.Ordinal));

    private static decimal ResolveBoundedConsensusEvidenceSupport(decimal enterpriseSupport,decimal externalSupport,WideConfiguration configuration)
    {
        var consensusThreshold=Math.Clamp(configuration.EvidenceConsensusThreshold,0,1);
        var externalOnlyDiscount=Math.Clamp(configuration.ExternalOnlySupportDiscount,0,1);
        var enterprise=Math.Clamp(enterpriseSupport,0,1);
        var external=Math.Clamp(externalSupport,0,1);
        if(enterprise>0&&external>0)
            return Math.Abs(enterprise-external)<=consensusThreshold?Math.Max(enterprise,external):enterprise;
        if(enterprise>0)return enterprise;
        if(external>0)return Math.Clamp(external*externalOnlyDiscount,0,1);
        return 0m;
    }

    // -----------------------------------------------------------------------------------------------
    // V2.1 Candidate Engine: build the candidate universe from the interpretive result sets, apply the
    // hard-constraint filter (violators are kept but flagged PRUNED, never silently dropped), score
    // each candidate against each surviving branch, and rank by the branch-importance-weighted
    // composite. Fail-soft: any LLM failure returns an empty collection.
    // -----------------------------------------------------------------------------------------------
    // V2.7 Candidate Validity: deterministic rejection of category/placeholder phrases that are not
    // concrete entities ("Other cities with high quality of life", "Best places to raise a family").
    // A valid candidate is a short proper-noun phrase; phrases containing category/plural/generic
    // words are rejected regardless of how they entered the pipeline.
    private static readonly HashSet<string> CandidateInvalidWords=new(StringComparer.OrdinalIgnoreCase)
    {
        // Category/plural/placeholder words only — never plain adjectives ("High Point, NC" is a real
        // city). A phrase containing any of these is a category description, not a concrete entity.
        "other","others","cities","places","towns","suburbs","areas","regions","locations","options",
        "various","several","many","some","etc","numerous","additional","remaining","alternative","alternatives",
        "venues","halls","reviews","ratings"
    };

    private static readonly HashSet<string> CandidateArtifactWords=new(StringComparer.OrdinalIgnoreCase)
    {
        "a","an","the","and","or","not","pro","con","what","why","how","when","where","who","instructions","instruction",
        "processor","processors","cpu","gpu","arm","fpga","cuda","august","june","view","see","get","share","about","with"
    };

    private static readonly HashSet<string> ActionCandidateVerbs=new(StringComparer.OrdinalIgnoreCase)
    {
        "add","adjust","analyze","batch","cache","change","decouple","detect","diagnose","disable","enable",
        "implement","increase","inspect","isolate","measure","monitor","move","optimize","parallelize","profile",
        "reduce","replace","schedule","split","tune","use","validate"
    };

    // V2.8.1 Attribute-Hypothesis Rejection, narrowed in V2.8.3: only NON-IDENTIFYING qualifiers
    // (geography/scale/generic — "Mercury (US)", "Mercury (large company)") mark a pseudo-candidate.
    // INDUSTRY qualifiers are how interpretive lists disambiguate real same-named entities —
    // "Mercury (Fintech)" was the fintech's ONLY interpretive name, and rejecting it silently
    // removed a legitimate entity from competition (candidate recall loss). Industry-qualified
    // references now survive; duplicates collapse via the qualifier-normalized dedup key below.
    private static readonly HashSet<string> NonIdentifyingQualifierWords=new(StringComparer.OrdinalIgnoreCase)
    {
        "us","usa","u.s.","europe","european","american","global","international","domestic","based",
        "company","companies","business","enterprise","sme","large","small","mid-size","midsize","startup"
    };

    private static bool IsAttributeHypothesis(string name)
    {
        var open=name.IndexOf('(');
        if(open<0)return false;
        var close=name.IndexOf(')',open+1);
        var qualifier=(close>open?name[(open+1)..close]:name[(open+1)..]).Trim();
        if(qualifier.Length==0)return false;
        var tokens=qualifier.Split([' ','-','/',','],StringSplitOptions.RemoveEmptyEntries);
        return tokens.Length>0&&tokens.All(token=>NonIdentifyingQualifierWords.Contains(token));
    }

    // V2.8.3 qualifier-normalized identity key: "Mercury (technology)" and "Mercury (technology
    // company)" are the same reference — core tokens plus identifying qualifier tokens (generic
    // filler removed), order-insensitive. Collapses qualifier phrasing variants without merging
    // distinct entities (different industries produce different keys).
    private static string CandidateIdentityKey(string name)
    {
        var open=name.IndexOf('(');
        var core=CanonicalTokens(name);
        var qualifierTokens=Array.Empty<string>();
        if(open>=0)
        {
            var close=name.IndexOf(')',open+1);
            var qualifier=(close>open?name[(open+1)..close]:name[(open+1)..]).Trim();
            qualifierTokens=qualifier.Split([' ','-','/',','],StringSplitOptions.RemoveEmptyEntries)
                .Where(token=>!NonIdentifyingQualifierWords.Contains(token))
                .Select(token=>token.ToLowerInvariant())
                .OrderBy(token=>token,StringComparer.Ordinal)
                .ToArray();
        }
        return string.Join(' ',core.Select(token=>token.ToLowerInvariant()))+"|"+string.Join(' ',qualifierTokens);
    }

    private static bool IsValidCandidateName(string name)
    {
        var trimmed=name.Trim();
        if(trimmed.Length<2||trimmed.Length>80)return false;
        var words=trimmed.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(words.Length>5)return false;
        if(words.Any(word=>CandidateInvalidWords.Contains(word.TrimEnd(','))))return false;
        if(words.All(word=>SubsetConnectiveTokens.Contains(word.Trim(',',':',';','.','(',')'))))return false;
        // V2.8.1: reject attribute-qualified hypotheses — dimensions masquerading as entities.
        if(IsAttributeHypothesis(trimmed))return false;
        // Must look like a proper noun: first alphabetic character uppercase.
        var firstLetter=trimmed.FirstOrDefault(char.IsLetter);
        if(firstLetter==default||!char.IsUpper(firstLetter))return false;
        // V3.4.4 Proper-Noun Density: entities are Title Case ("Austin, TX", "De La Salle University
        // Manila"); criterion/approach descriptions are sentence case ("Balanced multi-factor
        // approach", "Commute times under 30 minutes", "Significantly below-average violent crime
        // rates") - only their first word is capitalized. Excluding connective tokens (of/the/de...),
        // ALL significant alphabetic words of a real entity name start uppercase. Any lowercase
        // significant word marks the name as a description, not an entity - rejected.
        var significantWords=words
            .Select(word=>word.Trim(',','(',')'))
            .Where(word=>word.Length>0&&char.IsLetter(word[0])&&!SubsetConnectiveTokens.Contains(word))
            .ToArray();
        if(significantWords.Length>0&&!significantWords.All(word=>char.IsUpper(word[0])))return false;
        return true;
    }

    private static bool IsCandidateArtifact(string name)
    {
        var trimmed=name.Trim();
        if(CandidateArtifactWords.Contains(trimmed))return true;
        var tokens=trimmed.Split([' ','-','/'],StringSplitOptions.RemoveEmptyEntries).Select(token=>token.Trim(',',':',';','.','(',')')).Where(token=>token.Length>0).ToArray();
        return tokens.Length==1&&CandidateArtifactWords.Contains(tokens[0]);
    }

    // A legal SOURCE identity (a code/statute/case citation such as "Cal Civ Code", "Code of Civil
    // Procedure § 377.60", "Cal. Civ. Code § 1714", or a reporter cite) is EVIDENCE, never a competing
    // outcome candidate. Even after source snippets are excluded from harvesting, an LLM candidate seed
    // or interpretive item can still echo a code/citation name; reject those deterministically so a
    // source label can never normalize into an L1 outcome candidate (e.g. the "WC2 — Cal Civ Code" leak).
    private static bool IsLegalAuthorityCitationName(string name)
    {
        if(string.IsNullOrWhiteSpace(name))return false;
        var trimmed=name.Trim();
        // A section-symbol citation is always a source reference, not an outcome.
        if(trimmed.Contains('§'))return true;
        // Named statutory codes and reporter/section citations.
        return LegalCitationNamePatterns.Any(pattern=>pattern.IsMatch(trimmed));
    }

    private static readonly System.Text.RegularExpressions.Regex[] LegalCitationNamePatterns=
    [
        // "Civil Code", "Code of Civil Procedure", "Penal Code", "Cal Civ Code", "Cal. Civ. Code", etc.
        new(@"\b(?:civ(?:il)?|pen(?:al)?|prob(?:ate)?|veh(?:icle)?|lab(?:or)?|gov(?:ernment)?|evid(?:ence)?|bus(?:iness)?|health|welfare)\.?\s*(?:&|and|proc(?:edure)?\.?)?\s*code\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant|System.Text.RegularExpressions.RegexOptions.Compiled),
        new(@"\bcode\s+of\s+civil\s+procedure\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant|System.Text.RegularExpressions.RegexOptions.Compiled),
        // Section-number citation forms: "section 377.60", "sec. 377", "§ 1714", "U.S.C. 1332".
        new(@"\b(?:section|sec\.?|u\.?s\.?c\.?)\s*\d",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant|System.Text.RegularExpressions.RegexOptions.Compiled),
    ];

    private static bool IsValidCandidateForContract(string name,WideQueryContract? queryContract)
    {
        if(IsCandidateArtifact(name))return false;
        if(IsLegalAuthorityCitationName(name))return false;
        var candidateKind=queryContract?.CandidateKind;
        if(candidateKind is CandidateKindActionableSolution or CandidateKindDiagnosticStep or CandidateKindProcedureStep)
            return IsActionCandidate(name);
        return IsValidCandidateName(name);
    }

    private static bool HasNamedEntityAdmissionSupport(string name,WideQueryContract? queryContract,int interpretiveSupport,int distinctHosts,int exclusiveHosts,int requiredSupport)
    {
        if(queryContract?.CandidateKind is CandidateKindActionableSolution or CandidateKindDiagnosticStep or CandidateKindProcedureStep)return true;
        if(IsContractScopeOrCategoryEcho(name,queryContract))return false;
        var significantTokens=CanonicalTokens(name)
            .Select(token=>token.Trim(',',':',';','.','(',')'))
            .Where(token=>token.Length>0&&!SubsetConnectiveTokens.Contains(token))
            .ToArray();
        if(significantTokens.Length!=1)return true;
        if(IsCandidateArtifact(significantTokens[0]))return false;
        var required=Math.Max(requiredSupport,1);
        return interpretiveSupport>=required||exclusiveHosts>=2||(exclusiveHosts>=1&&distinctHosts>=required+1);
    }

    private static bool IsNamedEntityRankingContract(WideQueryContract? queryContract)=>
        string.Equals(queryContract?.CandidateKind,CandidateKindNamedEntity,StringComparison.OrdinalIgnoreCase)
        ||(!string.IsNullOrWhiteSpace(queryContract?.EntityType)&&queryContract?.CandidateKind is null);

    private static bool IsContractScopeOrCategoryEcho(string name,WideQueryContract? queryContract)
    {
        if(!IsNamedEntityRankingContract(queryContract))return false;
        var candidateTokens=CanonicalTokens(name)
            .Select(token=>StemToken(token.Trim(',',':',';','.','(',')')))
            .Where(token=>token.Length>2&&!SubsetConnectiveTokens.Contains(token))
            .ToArray();
        if(candidateTokens.Length==0)return false;
        var contractText=string.Join(' ',new[]{queryContract?.EntityType,queryContract?.TargetObject,queryContract?.GeographicConstraint,queryContract?.RankingConcept,queryContract?.OutputShape}.Where(value=>!string.IsNullOrWhiteSpace(value))!);
        var contractTokens=BuildQueryTopicTokens(contractText);
        if(contractTokens.Count==0)return false;
        var echoed=candidateTokens.Count(contractTokens.Contains);
        if(echoed==candidateTokens.Length)return true;
        if(candidateTokens.Length<=2&&echoed>0&&ContainsAny(contractText,[name]))return true;
        return IsVenueRankingContract(queryContract)&&(IsGeographicScopeCandidate(name)||IsGenericContentTitleCandidate(name)||IsAcronymConnectorPhrase(name));
    }

    private static bool IsVenueRankingContract(WideQueryContract? queryContract)
    {
        var text=string.Join(' ',new[]{queryContract?.EntityType,queryContract?.TargetObject,queryContract?.RankingConcept,queryContract?.OutputShape}.Where(value=>!string.IsNullOrWhiteSpace(value))!);
        return text.Contains("venue",StringComparison.OrdinalIgnoreCase)
            ||text.Contains("pool hall",StringComparison.OrdinalIgnoreCase)
            ||text.Contains("billiard",StringComparison.OrdinalIgnoreCase)
            ||text.Contains("play pool",StringComparison.OrdinalIgnoreCase)
            ||text.Contains("places to play",StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsGeographicScopeCandidate(string name)
    {
        var core=NormalizeCandidateDisplayName(name).Split('(')[0].Trim();
        var tokens=core.Split(' ',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(tokens.Length==0)return false;
        if(tokens.Any(token=>token.Equals("County",StringComparison.OrdinalIgnoreCase)||token.Equals("California",StringComparison.OrdinalIgnoreCase)||token.Equals("SoCal",StringComparison.OrdinalIgnoreCase)||token.Equals("NorCal",StringComparison.OrdinalIgnoreCase)))return true;
        return tokens.Length==2&&tokens[0] is "San" or "Santa" or "Los" or "Las";
    }

    private static bool IsGenericContentTitleCandidate(string name)
    {
        var tokens=CanonicalTokens(name).Select(token=>token.Trim(',',':',';','.','(',')')).Where(token=>token.Length>0).ToArray();
        return tokens.Length>0&&tokens[0].Equals("Best",StringComparison.OrdinalIgnoreCase)&&tokens.Any(token=>CandidateInvalidWords.Contains(token));
    }

    private static bool IsAcronymConnectorPhrase(string name)
    {
        var tokens=CanonicalTokens(name).Select(token=>token.Trim(',',':',';','.','(',')')).Where(token=>token.Length>0&&!SubsetConnectiveTokens.Contains(token)).ToArray();
        return tokens.Length>=2&&tokens.All(token=>token.Length is >=2 and <=5&&token.All(char.IsUpper));
    }

    private static bool IsActionCandidate(string name)
    {
        var trimmed=name.Trim();
        if(trimmed.Length<4||trimmed.Length>120)return false;
        var words=trimmed.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(words.Length<2||words.Length>9)return false;
        var first=words[0].Trim(',',':',';','.','(',')').TrimEnd('s').ToLowerInvariant();
        if(ActionCandidateVerbs.Contains(first))return true;
        return words.Any(word=>ActionCandidateVerbs.Contains(word.Trim(',',':',';','.','(',')').TrimEnd('s')))
            &&words.Any(word=>word.Contains("flush",StringComparison.OrdinalIgnoreCase)||word.Contains("buffer",StringComparison.OrdinalIgnoreCase)||word.Contains("stall",StringComparison.OrdinalIgnoreCase)||word.Contains("threshold",StringComparison.OrdinalIgnoreCase)||word.Contains("profil",StringComparison.OrdinalIgnoreCase)||word.Contains("queue",StringComparison.OrdinalIgnoreCase));
    }

    // V3.4.1: tokens of the query itself (base query plus any clarification-constraint text), used to
    // detect topic-echo pseudo-candidates. Singular/plural tolerant via a trailing-'s' stem.
    private static HashSet<string> BuildQueryTopicTokens(string query)
        =>query.Split([' ',',',';','/','(',')','-','\u2014',':','.','?','!'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Where(token=>token.Length>2)
            .Select(StemToken)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string StemToken(string token)=>token.Length>3&&token.EndsWith('s')?token[..^1]:token;

    // A candidate name whose canonical tokens ALL echo the query's own vocabulary is a topic label
    // ("Dividend Stocks", "High Yield Dividend"), not a competing entity. Names with at least one
    // token the query never mentioned ("Pfizer", "Realty Income") always survive.
    private static bool IsQueryTopicEcho(string name,HashSet<string> queryTopicTokens)
    {
        if(queryTopicTokens.Count==0)return false;
        var tokens=CanonicalTokens(name);
        return tokens.Length>0&&tokens.All(token=>token.Length<=2||queryTopicTokens.Contains(StemToken(token)));
    }

    // Stable methodology/criterion role detection. Unlike corpus-frequency genericity, this result
    // depends only on the candidate and the POLOXI query/branch contract for this execution. A label
    // whose identifying tokens are fully explained by one criterion branch is that criterion restated
    // as a candidate, not an independently named entity. Partial overlap is never enough, so proper
    // names that contain a criterion word remain eligible and must pass the normal evidence gates.
    private static bool IsMethodologyOrCriterionEcho(string name,IReadOnlyCollection<WideBranchRecord> branches)
    {
        var candidateTokens=CanonicalTokens(name)
            .Where(token=>token.Length>2)
            .Select(StemToken)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(candidateTokens.Count<2)return false;
        foreach(var branch in branches)
        {
            var branchTokens=BuildQueryTopicTokens($"{branch.DisplayName} {branch.Interpretation}");
            var explained=candidateTokens.Count(branchTokens.Contains);
            if(explained>=2&&candidateTokens.Count-explained<=1)return true;
        }
        return false;
    }

    private static bool IsUnsupportedMethodologyOrCriterionLabel(string name,IReadOnlyCollection<WideBranchRecord> branches,int exclusiveHosts)
        =>exclusiveHosts==0&&IsMethodologyOrCriterionEcho(name,branches);

    private enum CompetitionRole
    {
        ScoreableCriterion,
        HardConstraint,
        NonScoring
    }

    private static CompetitionRole ClassifyCompetitionRole(WideBranchRecord branch,WideQueryContract? queryContract)
    {
        if(string.Equals(branch.BranchRoleCode,WideBranchRoles.HardConstraint,StringComparison.OrdinalIgnoreCase))return CompetitionRole.HardConstraint;
        if(string.Equals(branch.BranchRoleCode,WideBranchRoles.Context,StringComparison.OrdinalIgnoreCase))return CompetitionRole.NonScoring;
        if(string.Equals(branch.BranchRoleCode,WideBranchRoles.Guardrail,StringComparison.OrdinalIgnoreCase))return CompetitionRole.ScoreableCriterion;
        if(IsHardConstraintBranch(branch,queryContract))return CompetitionRole.HardConstraint;
        if(IsNonScoringReasoningBranch(branch))return CompetitionRole.NonScoring;
        return CompetitionRole.ScoreableCriterion;
    }

    private static bool IsHardConstraintBranch(WideBranchRecord branch,WideQueryContract? queryContract)
    {
        var text=$"{branch.DisplayName} {branch.Interpretation}";
        if(ContainsAny(text,["hard constraint","constraint","eligibility","eligible only","must be","required to","only include"]))return true;
        if(queryContract?.HardConstraints is not{Count:>0})return false;
        var branchTokens=BuildQueryTopicTokens(text);
        foreach(var constraint in queryContract.HardConstraints)
        {
            var constraintTokens=BuildQueryTopicTokens(constraint).Where(token=>token.Length>3).ToArray();
            if(constraintTokens.Length<2)continue;
            var overlap=constraintTokens.Count(branchTokens.Contains);
            if(overlap>=Math.Min(3,constraintTokens.Length)&&overlap>=Math.Ceiling(constraintTokens.Length*.75m))return true;
        }
        return false;
    }

    private static bool IsNonScoringReasoningBranch(WideBranchRecord branch)
    {
        var text=$"{branch.DisplayName} {branch.Interpretation}";
        if(ContainsAny(text,["challenge the leader","challenge current leader","challenge leading candidate","challenge winner","stress-test the leader","stress test the leader","methodology to","method to","process instruction","evidence policy","required evidence quality","evidence quality","output requirement","answer format","citation requirement","cite sources","what does the user mean","clarify the meaning","interpret the request","determine appropriate time horizon","decide whether","investigate whether","retrieve evidence","gather evidence","information round"]))return true;
        return false;
    }

    private static bool IsGuardrailBranch(WideBranchRecord branch,WideQueryContract? queryContract)
    {
        var text=$"{branch.DisplayName} {branch.Interpretation}";
        if(ContainsAny(text,["minimum","acceptable","avoid","must","required","requirement","only include","eligibility","hard constraint","constraint","veto","disqualify","exclude"]))return true;
        if(queryContract?.HardConstraints is not{Count:>0})return false;
        return queryContract.HardConstraints.Any(constraint=>ContainsAny($"{constraint} {text}",["within budget","not too expensive","budget","maximum price","under $","below $","must be affordable","minimum safety","safe only","low crime required"]));
    }

    private static decimal ComputeGuardrailPenalty(IReadOnlyCollection<WideBranchRecord> branches,IReadOnlyDictionary<Guid,decimal> scores,WideConfiguration configuration,WideQueryContract? queryContract)
    {
        var veto=Math.Clamp(configuration.GuardrailVetoThreshold,0,1);
        var threshold=Math.Clamp(configuration.GuardrailAcceptableThreshold,0,1);
        if(threshold<=veto)threshold=Math.Min(1m,veto+.01m);
        var exponent=Math.Clamp(configuration.GuardrailPenaltyExponent,.01m,5m);
        var penalty=1m;
        foreach(var branch in branches.Where(branch=>IsGuardrailBranch(branch,queryContract)))
        {
            if(!scores.TryGetValue(branch.WideBranchId,out var score))continue;
            score=Math.Clamp(score,0,1);
            if(score>=threshold)continue;
            if(score<=veto)return 0m;
            var normalized=(score-veto)/(threshold-veto);
            penalty*=Math.Clamp((decimal)Math.Pow((double)normalized,(double)exponent),0,1);
        }
        return Math.Clamp(penalty,0,1);
    }

    private static bool ContainsAny(string text,IReadOnlyCollection<string> phrases)
        =>phrases.Any(phrase=>text.Contains(phrase,StringComparison.OrdinalIgnoreCase));

    // V2.7.1 Candidate Identity Resolution: collapse alias variants of the SAME entity ("Mercury",
    // "Mercury Technologies Inc.", "Mercury (finance)") into one canonical candidate BEFORE the
    // Candidate × Branch competition. String similarity alone NEVER merges — a token-prefix relation
    // is only a merge HYPOTHESIS; the merge happens only when evidence establishes identity: at least
    // one source host attests the more specific form AND the alias and canonical share ≥1 source host.
    // An alias appearing only on hosts where the specific form never appears stays separate (it may be
    // a different entity with the same short name). Deterministic, zero-LLM.
    // V2.7.2: only corporate LEGAL suffixes are noise. Descriptive name parts like "Technologies"
    // are distinguishing tokens ("Mercury Technologies" vs "Mercury Systems") and must be preserved,
    // otherwise a fintech "Mercury Technologies" collapses to bare "Mercury" and falsely merges into
    // a different Mercury entity — a candidate recall loss.
    private static readonly string[] CanonicalNoiseSuffixes=["inc","inc.","llc","corp","corp.","co","co.","ltd","ltd.","company","corporation"];

    private static string[] CanonicalTokens(string name)
    {
        var core=NormalizeCandidateDisplayName(name).Split('(')[0].Split(',')[0].Trim();
        return core.Split(' ',StringSplitOptions.RemoveEmptyEntries)
            .Where(token=>!CanonicalNoiseSuffixes.Contains(token,StringComparer.OrdinalIgnoreCase))
            .ToArray();
    }

    private static string NormalizeCandidateDisplayName(string name)
    {
        var trimmed=System.Text.RegularExpressions.Regex.Replace(name.Trim(),@"\s+"," ").Trim(' ',',',';',':','.','-','–','—');
        trimmed=System.Text.RegularExpressions.Regex.Replace(trimmed,@"^(?:in|near|around|within|across|throughout|inside|outside|from|for|to|at|on|with|about|regarding|including|include|includes|featuring|feature|features|ranked|ranking|best|top|the|a|an)\s+",string.Empty,System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant).Trim(' ',',',';',':','.','-','–','—');
        trimmed=System.Text.RegularExpressions.Regex.Replace(trimmed,@"\s+(?:is|are|was|were|has|have|offers|provides|features|includes|ranks|ranked|boasts)$",string.Empty,System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant).Trim(' ',',',';',':','.','-','–','—');
        while(trimmed.Length>0)
        {
            var cleaned=System.Text.RegularExpressions.Regex.Replace(trimmed,@"[\s,;:./\-–—]+(?:and|or|a|an)$",string.Empty,System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant).Trim(' ',',',';',':','.','-','–','—');
            if(cleaned.Length==trimmed.Length)return trimmed;
            trimmed=cleaned;
        }
        return trimmed;
    }

    private static IReadOnlyCollection<string> ExpandNormalizedCandidateNames(string name,WideQueryContract? queryContract)
    {
        var normalized=NormalizeCandidateDisplayName(name);
        if(normalized.Length==0)return [];
        var candidates=new List<string>{normalized};
        if(queryContract?.CandidateKind is CandidateKindActionableSolution or CandidateKindDiagnosticStep or CandidateKindProcedureStep)return candidates;
        var parts=System.Text.RegularExpressions.Regex.Split(normalized,@"\s+(?:and|&)\s+|\s*/\s*",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            .Select(NormalizeCandidateDisplayName)
            .Where(part=>part.Length>0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if(parts.Length is >=2 and <=4&&parts.All(part=>IsValidCandidateForContract(part,queryContract)))
            candidates.AddRange(parts);
        return candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IEnumerable<(string Name,string? Detail)> ExpandNormalizedCandidates(string name,string? detail,WideQueryContract? queryContract)
        =>ExpandNormalizedCandidateNames(name,queryContract).Select(expanded=>(expanded,detail));

    private static bool IsTokenPrefix(string[] shorter,string[] longer)
    {
        if(shorter.Length==0||shorter.Length>longer.Length)return false;
        for(var index=0;index<shorter.Length;index++)
            if(!string.Equals(shorter[index],longer[index],StringComparison.OrdinalIgnoreCase))return false;
        return true;
    }

    // V3.6.1 exclusive-mention test: a shorter name substring-matches every snippet that names a
    // longer entity starting with it ("Rolling Hills" matches every "Rolling Hills Estates"
    // snippet), so host overlap alone cannot prove identity for genuine prefix relations. The
    // shorter form is only a distinct entity when at least one snippet still mentions it AFTER all
    // occurrences of the longer form are removed — deterministic evidence that sources talk about
    // the short name on its own ("Rolling Hills is the smallest city on the Peninsula").
    private static bool HasExclusiveMention(string shorterName,string longerName,IReadOnlyCollection<WideExternalKnowledgeSnippet> knowledge)
    {
        foreach(var snippet in knowledge)
        {
            var text=$"{snippet.Title} {snippet.Snippet}";
            if(!text.Contains(shorterName,StringComparison.OrdinalIgnoreCase))continue;
            var stripped=text.Replace(longerName,string.Empty,StringComparison.OrdinalIgnoreCase);
            if(stripped.Contains(shorterName,StringComparison.OrdinalIgnoreCase))return true;
        }
        return false;
    }

    private static HashSet<string> MentioningHosts(string name,IReadOnlyCollection<WideExternalKnowledgeSnippet> knowledge)
    {
        var hosts=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var snippet in knowledge)
        {
            if(snippet.Title?.Contains(name,StringComparison.OrdinalIgnoreCase)!=true
                &&snippet.Snippet?.Contains(name,StringComparison.OrdinalIgnoreCase)!=true)continue;
            var host=Uri.TryCreate(snippet.Url,UriKind.Absolute,out var uri)?uri.Host:snippet.Url??string.Empty;
            if(!string.IsNullOrWhiteSpace(host))hosts.Add(host);
        }
        return hosts;
    }

    private static IReadOnlyList<(string Name,string? Detail)> CanonicalizeCandidates(IReadOnlyList<(string Name,string? Detail)> candidates,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,Dictionary<string,int> dimensionSupport)
    {
        candidates=candidates.Select(candidate=>(NormalizeCandidateDisplayName(candidate.Name),candidate.Detail)).Where(candidate=>candidate.Item1.Length>0).ToArray();
        if(candidates.Count<2)return candidates;
        // Most specific (most tokens) first so aliases merge INTO the specific canonical form.
        var ordered=candidates.Select(candidate=>(candidate.Name,candidate.Detail,Tokens:CanonicalTokens(candidate.Name))).OrderByDescending(item=>item.Tokens.Length).ToList();
        var canonical=new List<(string Name,string? Detail,string[] Tokens,HashSet<string> Hosts)>();
        var aliasTarget=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in ordered)
        {
            var itemHosts=MentioningHosts(item.Name,externalKnowledge);
            var merged=false;
            // V2.7.2 Candidate Recall Preservation: an alias whose tokens have a prefix relation with
            // MORE THAN ONE canonical entry is ambiguous between distinct entities ("Mercury" vs
            // "Mercury Systems" AND "Mercury Business Services"). Its host overlap is evidence of
            // ambiguity, not identity — a bare short name substring-matches every snippet naming any
            // entity that starts with it. Ambiguous aliases stay separate and compete on their own.
            var prefixMatches=canonical.Where(existing=>IsTokenPrefix(item.Tokens,existing.Tokens)||IsTokenPrefix(existing.Tokens,item.Tokens)).ToArray();
            if(prefixMatches.Length==1)
            {
                var existing=prefixMatches[0];
                // V2.8.6 identity merge: EXACTLY equal core tokens ("Overland Park, Kansas" vs
                // "Overland Park" — both tokenize to [Overland, Park] after the comma/paren strip) are
                // the SAME name, not a prefix hypothesis — merge unconditionally. Host evidence is only
                // required for genuine prefix relations where the shorter form might be a different entity.
                var identicalTokens=item.Tokens.Length==existing.Tokens.Length;
                // Merge hypothesis — confirm with evidence identity: the specific form is attested by at
                // least one host, and the alias shares at least one host with it.
                var specificHosts=existing.Tokens.Length>=item.Tokens.Length?existing.Hosts:itemHosts;
                // V3.6.1: genuine prefix relations (non-identical tokens) additionally require that the
                // shorter name has NO exclusive mentions — substring host overlap is otherwise guaranteed
                // and would conflate distinct sibling entities ("Rolling Hills" vs "Rolling Hills Estates").
                var(shorterName,longerName)=item.Tokens.Length<=existing.Tokens.Length?(item.Name,existing.Name):(existing.Name,item.Name);
                var distinctEntityAttested=!identicalTokens&&HasExclusiveMention(shorterName,longerName,externalKnowledge);
                if(identicalTokens||(!distinctEntityAttested&&specificHosts.Count>0&&(itemHosts.Overlaps(existing.Hosts)||itemHosts.Count==0)))
                {
                    aliasTarget[item.Name]=existing.Name;
                    existing.Hosts.UnionWith(itemHosts);
                    merged=true;
                }
            }
            if(!merged)canonical.Add((item.Name,item.Detail,item.Tokens,itemHosts));
        }
        // Fold alias dimension support into the canonical entry (max wins — support is evidence-backed).
        foreach(var(alias,target)in aliasTarget)
        {
            var aliasSupport=dimensionSupport.GetValueOrDefault(alias);
            if(aliasSupport>dimensionSupport.GetValueOrDefault(target))dimensionSupport[target]=aliasSupport;
        }
        return canonical.Select(item=>(item.Name,item.Detail)).ToList();
    }

    private sealed record RankingCompletionResult(IReadOnlyCollection<WideCandidateDto> Candidates,int LlmCalls,bool RecoveryAttempted);

    private static bool RequiresRankingCompletion(WideConfiguration configuration,WideQueryContract? queryContract,bool isContentEnumeration,IReadOnlyCollection<WideInterpretiveResultDto> interpretiveResults)=>
        !isContentEnumeration&&interpretiveResults.Any(result=>result.Items.Count>0)
        &&(string.Equals(NormalizeAnswerKind(configuration,queryContract?.AnswerKind),AnswerKindEntityRanking,StringComparison.OrdinalIgnoreCase)
            ||string.Equals(queryContract?.OutputShape,"ranked_list",StringComparison.OrdinalIgnoreCase)
            ||(queryContract?.RequestedCount??0)>0
            ||!string.IsNullOrWhiteSpace(queryContract?.RankingConcept));

    private static int EffectiveRankingContractCount(WideConfiguration configuration,WideQueryContract? queryContract,bool rankingCompletionRequired)=>
        queryContract?.RequestedCount>0?queryContract.RequestedCount.Value:rankingCompletionRequired?Math.Min(5,Math.Max(1,configuration.MaximumCandidates)):0;

    private static int DeliveredCandidateCount(IReadOnlyCollection<WideCandidateDto> candidates)=>candidates.Count(candidate=>!candidate.IsConstraintViolation);

    private static bool RankingContractSatisfied(IReadOnlyCollection<WideCandidateDto> candidates,int requiredCount)=>
        requiredCount<=0?DeliveredCandidateCount(candidates)>0:DeliveredCandidateCount(candidates)>=requiredCount;

    private static decimal BranchAllocationWeight(WideBranchRecord branch)
    {
        var structuralPrior=branch.InterpretationPrior>0?branch.InterpretationPrior:branch.Confidence;
        var confidencePenalty=branch.PoloxiConfidence>0?branch.PoloxiConfidence:1m;
        var allocation=structuralPrior*confidencePenalty;
        return Math.Clamp(allocation,.0001m,1m);
    }

    // RFN-H Option B: Recursive Fractional Normalized Hierarchical weighting with a soft confidence
    // penalty. Sibling branches allocate by structural intent prior × POLOXI branch-support confidence,
    // so weakly supported dimensions lose influence without being hard-pruned. If a scored parent has
    // scored descendants, the parent becomes a container and only the deepest scored units receive global
    // weight.
    private static IReadOnlyDictionary<Guid,decimal> CompileRfnGlobalBranchWeights(IReadOnlyCollection<WideBranchRecord> hierarchy,IReadOnlyCollection<WideBranchRecord> scoringBranches)
    {
        var scoringById=scoringBranches.GroupBy(branch=>branch.WideBranchId).ToDictionary(group=>group.Key,group=>group.First());
        if(scoringById.Count==0)return new Dictionary<Guid,decimal>();
        var branchById=hierarchy.Concat(scoringBranches).GroupBy(branch=>branch.WideBranchId).ToDictionary(group=>group.Key,group=>group.First());
        var relevantIds=new HashSet<Guid>(scoringById.Keys);
        foreach(var branch in scoringById.Values)
        {
            var current=branch;
            while(current.ParentWideBranchId is Guid parentId&&branchById.TryGetValue(parentId,out var parent))
            {
                if(!relevantIds.Add(parent.WideBranchId))break;
                current=parent;
            }
        }
        var relevantBranches=branchById.Values.Where(branch=>relevantIds.Contains(branch.WideBranchId)).ToArray();
        var childrenByParent=relevantBranches.Where(branch=>branch.ParentWideBranchId is not null).GroupBy(branch=>branch.ParentWideBranchId!.Value).ToDictionary(group=>group.Key,group=>group.OrderBy(child=>child.SortOrder).ToArray());
        var roots=relevantBranches.Where(branch=>branch.ParentWideBranchId is null||!relevantIds.Contains(branch.ParentWideBranchId.Value)).OrderBy(branch=>branch.SortOrder).ToArray();
        var weights=new Dictionary<Guid,decimal>();
        void Visit(WideBranchRecord branch,decimal globalWeight)
        {
            if(!childrenByParent.TryGetValue(branch.WideBranchId,out var children)||children.Length==0)
            {
                if(scoringById.ContainsKey(branch.WideBranchId))weights[branch.WideBranchId]=weights.GetValueOrDefault(branch.WideBranchId)+globalWeight;
                return;
            }
            var total=children.Sum(BranchAllocationWeight);
            if(total<=0)total=children.Length;
            foreach(var child in children)
            {
                var local=total<=0?1m/children.Length:BranchAllocationWeight(child)/total;
                Visit(child,globalWeight*local);
            }
        }
        var rootTotal=roots.Sum(BranchAllocationWeight);
        if(rootTotal<=0)rootTotal=roots.Length;
        foreach(var root in roots)
        {
            var local=rootTotal<=0?1m/roots.Length:BranchAllocationWeight(root)/rootTotal;
            Visit(root,local);
        }
        if(weights.Count==0)
        {
            var total=scoringById.Values.Sum(BranchAllocationWeight);
            if(total<=0)total=scoringById.Count;
            foreach(var branch in scoringById.Values)weights[branch.WideBranchId]=BranchAllocationWeight(branch)/total;
        }
        var sum=weights.Values.Sum();
        return sum<=0?weights:weights.ToDictionary(entry=>entry.Key,entry=>entry.Value/sum);
    }

    private static IReadOnlyCollection<WideCandidateDto> PostProcessRankingCandidates(IReadOnlyCollection<WideCandidateDto> candidates,WideSearchRequest request,WideConfiguration configuration,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge)
    {
        if(candidates.Count>1)candidates=DeduplicateCandidatesByCanonicalTokens(candidates,externalKnowledge);
        if(!string.IsNullOrWhiteSpace(request.ClarificationAnswer)&&candidates.Count>1)
            candidates=ReweightCandidatesByClarificationAnswer(candidates,request.ClarificationAnswer,configuration.ClarificationReweightBoost);
        return candidates;
    }

    private async Task<RankingCompletionResult> CompleteRankingAsync(WideSearchRequest request,Guid executionId,WideQueryContract? queryContract,IReadOnlyCollection<WideBranchRecord> survivors,IReadOnlyCollection<WideInterpretiveResultDto> interpretiveResults,IReadOnlyCollection<string> discoveredCandidates,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,WideConfiguration configuration,int llmCalls,bool rankingCompletionRequired,int requiredCount,CancellationToken cancellationToken)
    {
        IReadOnlyCollection<WideCandidateDto> candidates=[];
        var recoveryAttempted=false;

        if(interpretiveResults.Count>0&&llmCalls<configuration.MaximumTotalLlmCalls)
        {
            candidates=await CompeteCandidatesAsync(request,executionId,queryContract,survivors,interpretiveResults,discoveredCandidates,externalKnowledge,configuration,cancellationToken);
            if(candidates.Count>0)llmCalls++;
            candidates=PostProcessRankingCandidates(candidates,request,configuration,externalKnowledge);
        }

        if(!rankingCompletionRequired||RankingContractSatisfied(candidates,requiredCount))return new(candidates,llmCalls,recoveryAttempted);

        if(llmCalls<configuration.MaximumTotalLlmCalls)
        {
            recoveryAttempted=true;
            var recovered=await CompeteCandidatesAsync(request,executionId,queryContract,survivors,interpretiveResults,discoveredCandidates,externalKnowledge,configuration,cancellationToken,isRecoveryPass:true);
            if(recovered.Count>0)
            {
                llmCalls++;
                recovered=PostProcessRankingCandidates(recovered,request,configuration,externalKnowledge);
                if(DeliveredCandidateCount(recovered)>DeliveredCandidateCount(candidates))candidates=recovered;
            }
        }

        if(!RankingContractSatisfied(candidates,requiredCount))
        {
            var fallback=BuildInterpretiveFallbackCandidates(request,queryContract,survivors,interpretiveResults,externalKnowledge,configuration);
            if(DeliveredCandidateCount(fallback)>DeliveredCandidateCount(candidates))candidates=fallback;
        }

        return new(candidates,llmCalls,recoveryAttempted);
    }

    private IReadOnlyCollection<WideCandidateDto> BuildInterpretiveFallbackCandidates(WideSearchRequest request,WideQueryContract? queryContract,IReadOnlyCollection<WideBranchRecord> survivors,IReadOnlyCollection<WideInterpretiveResultDto> interpretiveResults,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,WideConfiguration configuration)
    {
        if(interpretiveResults.Count==0)return [];
        var queryTopicTokens=BuildQueryTopicTokens(request.Query);
        // Exclude disposition survivor branches from the echo keys on a legal EVALUATE run so a competing
        // disposition is not discarded here as a dimension-label echo (mirrors CompeteCandidatesAsync).
        var branchIdentityKeys=BuildBranchEchoKeys(survivors);
        var branchLookup=survivors.GroupBy(branch=>branch.DisplayName,StringComparer.OrdinalIgnoreCase).ToDictionary(group=>group.Key,group=>group.OrderByDescending(branch=>branch.PoloxiConfidence).First(),StringComparer.OrdinalIgnoreCase);
        var sourceBranches=interpretiveResults
            .Where(result=>result.Items.Count>0&&result.BranchStateCode!=WideBranchStates.Pruned)
            .Select(result=>(Result:result,Branch:branchLookup.GetValueOrDefault(result.BranchDisplayName)))
            .Where(item=>item.Branch is null||ClassifyCompetitionRole(item.Branch,queryContract)==CompetitionRole.ScoreableCriterion)
            .ToArray();
        if(sourceBranches.Length==0)return [];
        var scoringFallbackBranches=sourceBranches.Select(item=>item.Branch).Where(branch=>branch is not null).Select(branch=>branch!).ToArray();
        var branchWeights=scoringFallbackBranches.Length>0
            ?CompileRfnGlobalBranchWeights(survivors,scoringFallbackBranches)
                .GroupBy(entry=>scoringFallbackBranches.First(branch=>branch.WideBranchId==entry.Key).DisplayName,StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group=>group.Key,group=>group.Max(entry=>entry.Value),StringComparer.OrdinalIgnoreCase)
            :sourceBranches
                .GroupBy(item=>item.Result.BranchDisplayName,StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group=>group.Key,group=>group.Max(item=>Math.Clamp(item.Result.Confidence,.05m,1m)),StringComparer.OrdinalIgnoreCase);
        var totalBranchWeight=branchWeights.Values.Sum();
        if(totalBranchWeight<=0)return [];
        var requiredSupport=interpretiveResults.Count<=1?1:Math.Min(configuration.MinimumCandidateDimensionSupport,interpretiveResults.Count);
        var requestedCount=queryContract?.RequestedCount??0;
        var finalCount=Math.Max(configuration.MaximumCandidates,requestedCount);
        var candidates=new Dictionary<string,(string Name,string? Detail,Dictionary<string,decimal> Scores,HashSet<string> Dimensions)>(StringComparer.Ordinal);
        foreach(var(result,_)in sourceBranches)
        {
            var items=result.Items.Where(item=>!string.IsNullOrWhiteSpace(item.Name)).OrderBy(item=>item.RankNumber).ToArray();
            if(items.Length==0)continue;
            var maxRank=Math.Max(items.Max(item=>item.RankNumber),items.Length);
            foreach(var item in items)
            {
                var normalized=NormalizeCandidateDisplayName(item.Name);
                if(!IsValidCandidateForContract(normalized,queryContract)||IsQueryTopicEcho(normalized,queryTopicTokens)||branchIdentityKeys.Contains(CandidateIdentityKey(normalized)))continue;
                var key=CandidateIdentityKey(normalized);
                if(key.Length==0)continue;
                var rankScore=Math.Clamp((decimal)(maxRank-Math.Max(item.RankNumber,1)+1)/Math.Max(maxRank,1),0,1);
                var branchScore=Math.Clamp(.65m*rankScore+.35m*result.Confidence,0,1);
                if(!candidates.TryGetValue(key,out var existing))
                {
                    existing=(normalized,string.IsNullOrWhiteSpace(item.Detail)?null:item.Detail.Trim(),new(StringComparer.OrdinalIgnoreCase),new(StringComparer.OrdinalIgnoreCase));
                    candidates[key]=existing;
                }
                if(normalized.Length>existing.Name.Length)existing.Name=normalized;
                if(string.IsNullOrWhiteSpace(existing.Detail)&&!string.IsNullOrWhiteSpace(item.Detail))existing.Detail=item.Detail.Trim();
                if(!existing.Scores.TryGetValue(result.BranchDisplayName,out var current)||branchScore>current)existing.Scores[result.BranchDisplayName]=branchScore;
                existing.Dimensions.Add(result.BranchDisplayName);
                candidates[key]=existing;
            }
        }
        if(candidates.Count==0)return [];
        var ranked=candidates.Values.Select(candidate=>
        {
            var weightedQuality=branchWeights.Sum(branch=>branch.Value*candidate.Scores.GetValueOrDefault(branch.Key))/totalBranchWeight;
            var coverage=Math.Clamp(candidate.Scores.Keys.Where(branchWeights.ContainsKey).Sum(key=>branchWeights[key])/totalBranchWeight,0,1);
            var hosts=CountDistinctSourceHosts(candidate.Name,externalKnowledge);
            var evidenceConfidence=Math.Clamp((hosts<=1?.70m:Math.Min(1m,.70m+.15m*(hosts-1)))*(.5m+.5m*coverage),0,1);
            var support=Math.Max(candidate.Dimensions.Count,Math.Min(hosts,interpretiveResults.Count));
            var tier=support>=requiredSupport?"STRONG":candidate.Dimensions.Count+hosts>=requiredSupport?"MODERATE":"LIMITED";
            var composite=Math.Clamp(.85m*weightedQuality+.15m*Math.Min(1m,(decimal)hosts/Math.Max(requiredSupport,1)),0,1);
            var readiness=ResolveEssentialEvidenceReadiness(candidate.Name);
            return new WideCandidateDto(Guid.NewGuid(),0,candidate.Name,candidate.Detail,composite,candidate.Scores.OrderByDescending(score=>score.Value).Select(score=>new WideCandidateBranchScoreDto(score.Key,score.Value)).ToArray())
            {
                EvidenceCoverage=coverage,
                QualityScore=composite,
                EvidenceConfidence=evidenceConfidence,
                AdmissionModeCode="INTERPRETIVE_FALLBACK",
                SupportTierCode=tier,
                InterpretiveSupportCount=candidate.Dimensions.Count,
                EvidenceHostSupportCount=hosts,
                TotalSupportCount=candidate.Dimensions.Count+hosts,
                DecisionContractCode=ResolveContractCodeForCandidate(candidate.Name),
                EssentialEvidenceRequiredCount=readiness.Required,
                EssentialEvidenceSatisfiedCount=readiness.Satisfied,
                MissingEssentialEvidence=readiness.Missing,
                IsDecisionReady=readiness.Missing.Count==0
            };
        })
        .OrderByDescending(candidate=>candidate.CompositeScore)
        .ThenByDescending(candidate=>candidate.InterpretiveSupportCount)
        .ThenByDescending(candidate=>candidate.EvidenceHostSupportCount)
        .ThenBy(candidate=>candidate.DisplayName,StringComparer.OrdinalIgnoreCase)
        .Take(finalCount)
        .Select((candidate,index)=>candidate with{RankNumber=index+1})
        .ToArray();
        return ranked;
    }

    private async Task<IReadOnlyCollection<WideCandidateDto>> CompeteCandidatesAsync(WideSearchRequest request,Guid executionId,WideQueryContract? queryContract,IReadOnlyCollection<WideBranchRecord> survivors,IReadOnlyCollection<WideInterpretiveResultDto> interpretiveResults,IReadOnlyCollection<string> discoveredCandidates,IReadOnlyCollection<WideExternalKnowledgeSnippet> externalKnowledge,WideConfiguration configuration,CancellationToken cancellationToken,bool isRecoveryPass=false)
    {
        // V2.9.3 Recovery Pass invariant: POLOXI never relaxes evidence requirements to fill Top N;
        // recovery only recognizes additional INDEPENDENT support that the normal candidate-discovery
        // path did not fully credit. requiredSupport is NEVER lowered. In recovery mode:
        //   - discovery admits single-host evidence names into the SCORED pool (they still face the gate),
        //   - the admission gate credits RecoverySupport = DistinctInterpretiveDimensions +
        //     DistinctEvidenceHosts (repeat mentions within one branch and repeat articles from one
        //     host each count once — support is signal diversity, never raw mention count).
        var minimumDiscoverySourceHosts=isRecoveryPass?1:2;
        // V3.4.1 Query-Topic Echo filter: the evidence-harvest and LLM lists can echo the query's own
        // topic vocabulary as pseudo-candidates ("High Yield Dividend", "Dividend Stocks" for a
        // dividend-stock ranking) because article titles repeat the query terms across many sources.
        // Continuation evidence reuse widened the pool and made these echoes clear the 2-host gate.
        // A name whose canonical tokens ALL appear in the query text (singular/plural tolerant)
        // describes the topic, not a competing entity - deterministically rejected from the pool.
        // Real entities (Pfizer, Realty Income) are never named inside a ranking query.
        var queryTopicTokens=BuildQueryTopicTokens(request.Query);
        try
        {
            // V3 semantic firewall: keep POLOXI's existing broad narrowing behavior, but protect only
            // the numerical Candidate × Branch matrix. Root/surviving branches still guide narrowing,
            // evidence, uncertainty, and explanation; only obvious process/constraint artifacts are
            // prevented from becoming bogus candidate scores (for example "Challenge the leader = 100%").
            var topSurvivors=survivors.Where(branch=>branch.BranchStateCode is WideBranchStates.Active or WideBranchStates.Secondary).OrderByDescending(branch=>branch.PoloxiConfidence).Take(8);
            var rootDimensions=survivors.Where(branch=>branch.LevelNumber==1
                &&branch.BranchStateCode!=WideBranchStates.Pruned)
                .OrderByDescending(branch=>branch.PoloxiConfidence)
                .Take(6);
            var competitionCandidates=topSurvivors.Concat(rootDimensions).DistinctBy(branch=>branch.WideBranchId).OrderByDescending(branch=>branch.PoloxiConfidence).Take(10).ToArray();
            var branches=competitionCandidates.Where(branch=>ClassifyCompetitionRole(branch,queryContract)==CompetitionRole.ScoreableCriterion&&!IsDispositionBranch(branch)).ToArray();
            // Legal-decision scoring-axis recovery: on a legal EVALUATE run the hierarchy can narrow
            // ENTIRELY into competing dispositions (demoted to NonScoring), leaving no scoreable survivor
            // branch. The dispositions still compete as CANDIDATES below, but with no scoring axis the
            // Candidate x Branch matrix bailed here with return [], so every outcome showed "Not scored".
            // The true evaluative axes for the matter are the normalization gate's REGISTERED SHARED
            // DEPENDENCIES (the procedural/factual/burden/evidentiary propositions ProjectFactorInventory
            // already treats as global factors). Materialize them as scoring-axis branches so the
            // competition runs over the real decision factors. Not fabricated: every axis is a validated
            // plan dependency with a deterministic id/label. Evidence coverage stays 0 so the determinacy
            // gate keeps the run UNVERIFIED. Strictly gated to a legal EVALUATE run with a VALID plan.
            // Synthetic scoring-axis recovery: when no scoreable hierarchy branch survived (a matter that
            // narrowed entirely into competing dispositions), fall back to the normalization plan's shared
            // dependencies. This only requires the plan to CARRY dependencies — NOT that the whole plan be
            // IsValid — because an otherwise-invalid plan (e.g. no explicit candidate→dependency edges)
            // can still expose legitimate shared scoring axes. Gating on Plan.IsValid here left
            // disposition-only matters with zero axes, so competition returned [] and the overview showed
            // "0% support" with dashed metrics.
            if(branches.Length==0&&IsLegalDecisionEvaluationRun
                &&_legalNormalization is{} planForAxes
                &&planForAxes.Plan.Dependencies.Count>0)
            {
                branches=planForAxes.Plan.Dependencies
                    .Where(dep=>!string.IsNullOrWhiteSpace(dep.Label)||!string.IsNullOrWhiteSpace(dep.Question))
                    .Take(10)
                    .Select((dep,idx)=>new WideBranchRecord(
                        Guid.NewGuid(),executionId,null,request.TenantId,1,
                        $"SYN-DEP-{idx+1}",
                        (string.IsNullOrWhiteSpace(dep.Label)?dep.Question:dep.Label)!.Trim(),
                        string.IsNullOrWhiteSpace(dep.Question)?dep.Label.Trim():dep.Question!.Trim(),
                        null,null,"INTERPRETIVE",0,0.5m,false,null,false,null,idx)
                    {
                        BranchStateCode=WideBranchStates.Active,
                        BranchRoleCode=WideBranchRoles.Preference,
                        InterpretationPrior=0.5m,
                        EvidenceSupport=0m,
                        PoloxiConfidence=0.5m,
                    })
                    .ToArray();
                if(branches.Length>0)
                    logger.LogInformation("Wide2 EVALUATE synthesized {Count} scoring axis(es) from the normalization plan's shared dependencies for matter {MatterId} (hierarchy narrowed entirely into dispositions).",branches.Length,_matterContext?.MatterId);
            }
            if(branches.Length==0)return [];
            // V3.5 Hierarchical Roll-Up: the progressive-narrowing children of each scoring dimension
            // carry concrete meaning ("Safe Environment" -> "Low Violent Crime Rate", "Police Response
            // Time"). Scoring those children and rolling them up makes each parent dimension's score
            // derived from specifics instead of one coarse judgment \u2014 WITHOUT double counting, because
            // the composite still sums over the parent branches only. Children are capped per parent
            // and by a confidence floor so the prompt stays bounded and noise branches stay out.
            var scoringBranchIds=branches.Select(branch=>branch.WideBranchId).ToHashSet();
            var childBranches=survivors
                .Where(branch=>branch.ParentWideBranchId is not null&&scoringBranchIds.Contains(branch.ParentWideBranchId.Value)
                    &&!branch.IsEliminated&&branch.PoloxiConfidence>=.15m&&!scoringBranchIds.Contains(branch.WideBranchId)
                    &&ClassifyCompetitionRole(branch,queryContract)==CompetitionRole.ScoreableCriterion&&!IsDispositionBranch(branch))
                .GroupBy(branch=>branch.ParentWideBranchId!.Value)
                .SelectMany(group=>group.OrderByDescending(branch=>branch.PoloxiConfidence).Take(5))
                .Take(20)
                .ToArray();
            var childrenByParent=childBranches.ToLookup(branch=>branch.ParentWideBranchId!.Value);
            // V2.3 candidate admission: a candidate must appear in enough distinct interpretive
            // dimensions to compete for the OVERALL answer. Appearing in a single interpretive list
            // (for example an affordability-only ranking) is not cross-dimensional support; such
            // candidates are flagged as exclusions with a reason \u2014 kept visible, never silently dropped.
            var dimensionSupport=interpretiveResults
                .SelectMany(result=>result.Items.SelectMany(item=>ExpandNormalizedCandidateNames(item.Name,queryContract).Select(name=>(result.BranchDisplayName,Name:name))))
                .Distinct(new CandidateDimensionComparer())
                .GroupBy(entry=>entry.Name,StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group=>group.Key,group=>group.Count(),StringComparer.OrdinalIgnoreCase);
            var requiredSupport=interpretiveResults.Count<=1?1:Math.Min(configuration.MinimumCandidateDimensionSupport,interpretiveResults.Count);
            // V2.5 cardinality: an explicit requested count ("top 10") controls the delivered ranking.
            // Discovery is deliberately wider so the average interpretive candidate list is only one
            // signal, not the ceiling for the final competition.
            var requestedCount=queryContract?.RequestedCount??0;
            var finalCount=Math.Max(configuration.MaximumCandidates,requestedCount);
            var discoveryCount=Math.Min(100,Math.Max(finalCount*4,25));
            // V2.7 Candidate Discovery: the competition scores the FULL candidate universe, not just the
            // candidates the interpretive lists happened to name. Evidence-harvested candidates (strong
            // entities named by retrieved sources — e.g. a #1 city in a live ranking) are merged into the
            // scored pool after deterministic validity filtering. Category/placeholder phrases are
            // rejected everywhere — they are descriptions, not entities.
            // V3.4.6 Branch-Echo Rejection: mini-tier models sometimes emit a branch's own display name
            // ("Low Violent Crime Rates") as an interpretive result item. A candidate whose canonical
            // identity equals any hierarchy branch name is a dimension label leaking into the pool, never
            // a competing entity. On a legal EVALUATE run disposition survivor branches are excluded from
            // the echo keys so a competing disposition is never discarded as a dimension label.
            var branchIdentityKeys=BuildBranchEchoKeys(survivors);
            // V3.11: IsContractScopeOrCategoryEcho previously ran only at the late admission gate, so
            // scope echoes (the query's own state/region) entered the pool, inflated N (corrupting the
            // entropy basis) and wasted matrix tokens before being ruled out. Same check, applied at
            // pool entry — semantics unchanged, pollution prevented.
            var interpretiveCandidates=interpretiveResults.SelectMany(result=>result.Items.SelectMany(item=>ExpandNormalizedCandidates(item.Name,item.Detail,queryContract))).Where(item=>IsValidCandidateForContract(item.Name,queryContract)&&!IsQueryTopicEcho(item.Name,queryTopicTokens)&&!IsContractScopeOrCategoryEcho(item.Name,queryContract)&&!branchIdentityKeys.Contains(CandidateIdentityKey(item.Name))).GroupBy(item=>CandidateIdentityKey(item.Name),StringComparer.Ordinal).Select(group=>group.OrderByDescending(item=>item.Name.Length).First()).ToArray();
            var knownNames=interpretiveCandidates.Select(item=>item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Discovered candidates ranked by independent-source diversity so the strongest evidence-named
            // entities are merged first; annotated so their admission path is visible and explainable.
            var evidenceCandidates=discoveredCandidates
                .SelectMany(name=>ExpandNormalizedCandidateNames(name,queryContract))
                .Where(name=>IsValidCandidateForContract(name,queryContract)&&!knownNames.Contains(name)&&!IsQueryTopicEcho(name,queryTopicTokens)&&!IsContractScopeOrCategoryEcho(name,queryContract)&&!branchIdentityKeys.Contains(CandidateIdentityKey(name)))
                .Select(name=>(Name:name,Hosts:CountDistinctSourceHosts(name,externalKnowledge)))
                .Where(item=>item.Hosts>=minimumDiscoverySourceHosts)
                .OrderByDescending(item=>item.Hosts)
                .Take(discoveryCount)
                .Select(item=>(item.Name,Detail:(string?)$"Discovered from retrieved evidence ({item.Hosts} independent sources)."))
                .ToArray();
            // R4 legal-decision pool entry: on a matter-backed EVALUATE run the REGISTERED competing
            // dispositions arrive via discoveredCandidates (the normalization gate's competitionBasis).
            // They are enumerated tribunal outcomes, NOT corpus entities, so on a zero-evidence run they
            // carry no evidence hosts and are not interpretive-list items - the host-floor pool gates below
            // would drop them BEFORE the in-pool disposition-admission logic (LIMITED tier) can fire,
            // leaving the pool empty and the competition reported "Not executed" despite valid registration.
            // Admit genuine dispositions into the pool here so the Candidate x Branch competition executes;
            // evidence confidence stays 0 and the downstream determinacy gate keeps the run UNVERIFIED, so
            // no verified winner is ever claimed. Strictly gated to a legal EVALUATE run + IsDecisionOutcome
            // recognition, so non-legal entity ranking is untouched and only real dispositions bypass the
            // host floor.
            // When the normalization gate produced a VALID plan, the incoming discoveredCandidates ARE the
            // gate's authoritative EligibleCandidateNames — already role-classified and identity-normalized.
            // Re-gating them through (a) the verb-based IsDecisionOutcomeCandidate heuristic or (b) the
            // Title-Case proper-noun validity check (IsValidCandidateForContract → IsValidCandidateName)
            // silently discards every registered candidate that is a noun-form, SENTENCE-CASE legal
            // disposition (e.g. "Confidential negotiated settlement" — lowercase significant words mark it as
            // a "description" and the proper-noun rule rejects it). That collapsed a 59-candidate universe to
            // zero and reported NO_COMPETING_CANDIDATES. A gate-registered candidate is valid BY REGISTRATION,
            // not by capitalization: trust the gate and admit directly. Both heuristics are kept ONLY for the
            // legacy path (no valid plan) so non-legal / unregistered runs are untouched. Evidence confidence
            // stays 0 and the downstream determinacy gate keeps the run UNVERIFIED.
            var hasValidNormalizationPlan=_legalNormalization is{Plan.IsValid:true};
            var dispositionCandidates=IsLegalDecisionEvaluationRun
                ?discoveredCandidates
                    .SelectMany(name=>ExpandNormalizedCandidateNames(name,queryContract))
                    .Where(name=>(hasValidNormalizationPlan
                            ||(IsDecisionOutcomeCandidate(name)&&IsValidCandidateForContract(name,queryContract)))
                        &&!knownNames.Contains(name)&&!branchIdentityKeys.Contains(CandidateIdentityKey(name)))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(name=>(Name:name,Detail:(string?)"Registered competing legal disposition admitted for adjudication; evidence confidence is established separately."))
                    .ToArray()
                :[];
            var dispositionPoolKeys=dispositionCandidates
                .Select(item=>CandidateIdentityKey(item.Name))
                .Where(key=>key.Length>0)
                .ToHashSet(StringComparer.Ordinal);
            var provisionalCandidateNames=CanonicalizeCandidates(interpretiveCandidates.Concat(evidenceCandidates).Concat(dispositionCandidates).ToArray(),externalKnowledge,dimensionSupport).ToArray();
            if(provisionalCandidateNames.Length==0)return [];
            var provisionalPoolNames=provisionalCandidateNames.Select(candidate=>candidate.Name).ToArray();
            var provisionalExclusiveHosts=CountExclusiveSourceHosts(provisionalPoolNames,externalKnowledge);
            var candidateNames=provisionalCandidateNames
                .Select(candidate=>(Candidate:candidate,InterpretiveSupport:dimensionSupport.GetValueOrDefault(candidate.Name),EvidenceHosts:CountDistinctSourceHosts(candidate.Name,externalKnowledge),ExclusiveHosts:provisionalExclusiveHosts.GetValueOrDefault(candidate.Name)))
                .Where(item=>!IsUnsupportedMethodologyOrCriterionLabel(item.Candidate.Name,branches,item.ExclusiveHosts)
                    &&(item.EvidenceHosts>0||item.InterpretiveSupport>0
                        ||dispositionPoolKeys.Contains(CandidateIdentityKey(item.Candidate.Name))))
                .OrderByDescending(item=>item.InterpretiveSupport)
                .ThenByDescending(item=>item.EvidenceHosts)
                .ThenByDescending(item=>item.ExclusiveHosts)
                .ThenBy(item=>item.Candidate.Name.Length)
                .Take(discoveryCount)
                .Select(item=>item.Candidate)
                .ToArray();
            // V2.8.2 Support Lineage Repair: dimensionSupport is keyed by RAW interpretive item names
            // ("Mercury (fintech platform)"). Canonicalization (V2.7.2) no longer merges ambiguous
            // aliases and attribute-hypotheses (V2.8.1) never enter the candidate list, so their
            // per-dimension support was stranded on names that no longer compete — canonical entities
            // then failed the cross-dimensional admission gate with support=1 and were zeroed. The
            // V2.7 evidence-based support rule now applies to EVERY canonical candidate, not only
            // evidence-discovered ones: independent source hosts attesting the entity are the
            // admission evidence, capped by the number of interpretation dimensions.
            foreach(var(name,_)in candidateNames)
            {
                var mentionHosts=CountDistinctSourceHosts(name,externalKnowledge);
                var evidenceSupport=Math.Min(mentionHosts,interpretiveResults.Count);
                if(evidenceSupport>dimensionSupport.GetValueOrDefault(name))dimensionSupport[name]=evidenceSupport;
            }
            // V2.9.3: pure interpretive-dimension support per candidate (distinct dimensions only —
            // the (dimension, candidate) pairs above are already deduplicated, so repeated mentions
            // inside one interpretive branch count as ONE branch-support signal). Kept separate from
            // the host-augmented dimensionSupport so recovery support and audit provenance are exact.
            var interpretiveSupport=interpretiveResults
                .SelectMany(result=>result.Items.SelectMany(item=>ExpandNormalizedCandidateNames(item.Name,queryContract).Select(name=>(result.BranchDisplayName,Name:name))))
                .Distinct(new CandidateDimensionComparer())
                .GroupBy(entry=>entry.Name,StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group=>group.Key,group=>group.Count(),StringComparer.OrdinalIgnoreCase);
            if(candidateNames.Length==0)return [];
            // V3.10 EEA + FD: exclusive-host attribution and fragment domination are computed once
            // over the FINAL candidate pool (post-canonicalization) so every merit decision below
            // uses the same run-relative, deterministic signals. Zero LLM calls.
            var poolNames=candidateNames.Select(candidate=>candidate.Name).ToArray();
            var exclusiveHostCounts=CountExclusiveSourceHosts(poolNames,externalKnowledge);
            var dominatedFragments=FindDominatedFragments(poolNames,exclusiveHostCounts,externalKnowledge);
            var branchList=string.Join('\n',branches.Select((branch,index)=>$"B{index+1}. {branch.DisplayName}: {branch.Interpretation}"));
            // V3.5: child sub-criteria are appended as S-labelled lines referencing their parent so the
            // model scores every candidate on the narrowed specifics too. They do NOT enter the
            // composite directly — they feed the parent's roll-up.
            if(childBranches.Length>0)
            {
                var parentIndexById=branches.Select((branch,index)=>(branch.WideBranchId,Index:index+1)).ToDictionary(pair=>pair.WideBranchId,pair=>pair.Index);
                var childList=string.Join('\n',childBranches.Select((branch,index)=>$"S{index+1} (sub-criterion of B{parentIndexById[branch.ParentWideBranchId!.Value]}). {branch.DisplayName}: {branch.Interpretation}"));
                branchList=$"{branchList}\n{childList}";
            }
            // The Candidate x Branch matrix scoring prompt is re-sent on EVERY chunk (and again on each
            // recovery re-ask). It already carries the full dimension set via branchList and the deterministic
            // Factor Inventory via assessmentBasis, so the verbose SELECTED DOMAIN PACK configuration block
            // (28 dimensions + 274 L2 concept nodes, 60k+ chars when "Use Domain Pack" is on) is redundant
            // here and, repeated per chunk, pushes systemPrompt+userPrompt past the governed input guard
            // (Intelligence.Safety.MaximumInputCharacters). That tripped INPUT_LENGTH_EXCEEDED on every chunk,
            // so the whole competition returned zero scored candidates and the Overview fell back to the
            // misleading "competition did not run / 0%" cards. Bound the prefix and DROP the pack block
            // (packBudget=0) for scoring, exactly as the answer-synthesis stage already does.
            var contractContext=BoundContractContext((queryContract is null?"(none)":BuildQueryContractContext(queryContract))+BuildMatterContextSection(),ContractContextPrefixBudgetChars,0);
            // Evidence-grounded assessment basis: the deterministic Factor Inventory (configured factor ids,
            // propositions, actual matter values, availability, verification, contradictions, unresolved
            // obligations) plus admitted evidence excerpts. This is the ONLY material the matrix may assess
            // against; the prompt returns null for any cell this basis cannot support.
            var assessmentBasis=BuildMatrixAssessmentBasis(branches.Concat(childBranches).ToArray());
            var candidateKind=queryContract?.CandidateKind??CandidateKindNamedEntity;
            var matrixBranches=branches.Concat(childBranches).ToArray();
            var branchesByName=matrixBranches.GroupBy(branch=>branch.DisplayName.Trim(),StringComparer.OrdinalIgnoreCase).ToDictionary(group=>group.Key,group=>group.First(),StringComparer.OrdinalIgnoreCase);
            WideBranchRecord? ResolveBranch(string echoed)
            {
                var cleaned=echoed.Trim();
                var labelMatch=System.Text.RegularExpressions.Regex.Match(cleaned,@"^[BS]\d+(\s*\([^)]*\))?\.\s*");
                if(labelMatch.Success)cleaned=cleaned[labelMatch.Length..].Trim();
                var colon=cleaned.IndexOf(':');
                var withoutDetail=colon>0?cleaned[..colon].Trim():cleaned;
                if(branchesByName.TryGetValue(cleaned,out var branch))return branch;
                if(branchesByName.TryGetValue(withoutDetail,out branch))return branch;
                var contains=matrixBranches.Where(candidate=>cleaned.Contains(candidate.DisplayName,StringComparison.OrdinalIgnoreCase)||candidate.DisplayName.Contains(withoutDetail,StringComparison.OrdinalIgnoreCase)).ToArray();
                return contains.Length==1?contains[0]:null;
            }
            // V3.11 Matrix Chunking + Re-Ask: a single Candidate × Branch call over a large pool
            // (40 candidates × 20+ branch lines) exceeds what mini-tier models reliably echo in one
            // structured response — most of the pool silently came back unscored and every omitted
            // candidate fell to the ruled-out floor. The matrix is now scored in bounded chunks against
            // the SAME branches, prompt, and schema, and pool candidates still unresolved after the
            // chunked pass get exactly one targeted re-ask call. Each chunk is fail-soft so one bad
            // response degrades coverage instead of zeroing the whole competition.
            // Cells the model explicitly returned as null (insufficient supplied material). Keyed by resolved
            // candidate name -> branch ids. These are withheld from recovery re-asks, interpretive gap fill and
            // the baseline prior so a declared-insufficient cell can never acquire invented numeric support.
            var insufficientCells=new Dictionary<string,HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);
            async Task<List<WideCandidateScore>> ScoreCandidateChunkAsync((string Name,string? Detail)[] chunk,IReadOnlyCollection<WideBranchRecord>? requestedBranches=null)
            {
                try
                {
                    var candidateList=string.Join('\n',chunk.Select((candidate,index)=>$"C{index+1}. {candidate.Name}: {candidate.Detail}"));
                    var requestedBranchList=requestedBranches is null
                        ?branchList
                        :string.Join('\n',requestedBranches.Select((branch,index)=>$"B{index+1}. {branch.DisplayName}: {branch.Interpretation}"));
                    var matrixPrompt=$"Question: {request.Query}\n{contractContext}\nCandidate kind: {candidateKind}\nInterpretation branches:\n{requestedBranchList}\n{assessmentBasis}Candidates:\n{candidateList}";
                    VerifyMatterPrompt(matrixPrompt,"WIDE_CANDIDATE_MATRIX");
                    var result=await aiProviderRouter.GenerateAsync(request.TenantId,"INTELLIGENCE_WIDE_ANSWER",
                        await GetWideSystemPromptAsync(request,IntelligencePromptCodes.WideCandidateMatrix,cancellationToken),
                        matrixPrompt,
                        CandidateScoringSchema,request.CorrelationId,new("Intelligence",null,null,request.Query,"WIDE_CANDIDATE_MATRIX",executionId,request.CorrelationId,"Intelligent Search Wide"),MechanicalModel(configuration,request),cancellationToken);
                    var chunkProposal=JsonSerializer.Deserialize<WideCandidateAssessmentProposal>(result.Content,JsonOptions);
                    var scored=new List<WideCandidateScore>();
                    var nullCells=0;
                    foreach(var assessment in chunkProposal?.Candidates??[])
                    {
                        var cells=assessment.BranchScores??[];
                        var resolvedForNull=ResolveCandidateName(assessment.Name);
                        foreach(var cell in cells.Where(cell=>cell.EvidenceScore is null))
                        {
                            nullCells++;
                            if(resolvedForNull is null||ResolveBranch(cell.BranchDisplayName) is not{} nullBranch)continue;
                            var set=insufficientCells.TryGetValue(resolvedForNull,out var existingSet)?existingSet:insufficientCells[resolvedForNull]=[];
                            set.Add(nullBranch.WideBranchId);
                        }
                        scored.Add(new WideCandidateScore(assessment.Name,assessment.Detail,assessment.ViolatesConstraint,assessment.ConstraintViolationReason,
                            cells.Where(cell=>cell.EvidenceScore is not null).Select(cell=>new WideCandidateBranchEvidence(cell.BranchDisplayName,cell.EvidenceScore!.Value)).ToArray())
                            {IsEntityOfRequestedKind=assessment.IsEntityOfRequestedKind});
                    }
                    if(nullCells>0)logger.LogInformation("LEGAL-TRACE stage=candidate-matrix outcome=INSUFFICIENT_CELLS candidates={Candidates} nullCells={NullCells}",chunk.Length,nullCells);
                    return scored;
                }
                catch(Exception ex)when(!cancellationToken.IsCancellationRequested)
                {
                    // Fail-soft per chunk, but never silent: a rejected/failed matrix call (e.g. an output-length
                    // safety rejection) otherwise masquerades as a zero-candidate competition downstream.
                    logger.LogWarning(ex,"LEGAL-TRACE stage=candidate-matrix outcome=CHUNK_FAILED candidates={Candidates} branches={Branches} message={Message}",chunk.Length,requestedBranches?.Count??matrixBranches.Length,ex.Message);
                    return [];
                }
            }
            // V2.8.2 Candidate Identity Resolution on echo: candidates are prompted as "C<n>. Name:
            // Detail" — the echoed name may carry the label or detail. Resolve back to the SUPPLIED
            // canonical name so dimension-support admission and evidence lookups key on the same
            // identity the pipeline built, not on the model's echo formatting.
            string? ResolveCandidateName(string echoed)
            {
                var cleaned=echoed.Trim();
                var labelMatch=System.Text.RegularExpressions.Regex.Match(cleaned,@"^C\d+\.\s*");
                if(labelMatch.Success)cleaned=cleaned[labelMatch.Length..].Trim();
                if(candidateNames.Any(item=>string.Equals(item.Name,cleaned,StringComparison.OrdinalIgnoreCase)))return cleaned;
                var colon=cleaned.IndexOf(':');
                var withoutDetail=colon>0?cleaned[..colon].Trim():cleaned;
                var supplied=candidateNames.FirstOrDefault(item=>string.Equals(item.Name,withoutDetail,StringComparison.OrdinalIgnoreCase));
                if(supplied.Name is not null)return supplied.Name;
                // Canonical-identity fallback: models often echo a qualified form of the supplied name
                // ("Iloilo City, Iloilo" for pool name "Iloilo City"). A strict string miss silently
                // dropped the candidate's scores. Resolve via CandidateIdentityKey so qualifier
                // phrasing variants map back to the supplied canonical name; ambiguity still fails.
                var echoKey=CandidateIdentityKey(withoutDetail);
                if(echoKey.Length==0)return null;
                var byIdentity=candidateNames.Where(item=>string.Equals(CandidateIdentityKey(item.Name),echoKey,StringComparison.Ordinal)).ToArray();
                return byIdentity.Length==1?byIdentity[0].Name:null;
            }
            var scoredByCandidate=new Dictionary<string,WideCandidateScore>(StringComparer.OrdinalIgnoreCase);
            var scoredCandidateOrder=new List<string>();
            // Merge on canonical Candidate × Branch identity. Repeated anchor rows and recovery rows
            // may fill omitted cells, but the first accepted value for an existing cell is immutable.
            void MergeScores(IEnumerable<WideCandidateScore> scores)
            {
                foreach(var score in scores)
                {
                    var resolved=ResolveCandidateName(score.Name);
                    if(resolved is null)continue;
                    var normalizedScores=(score.BranchScores??[])
                        .Select(branchScore=>(Score:branchScore,Branch:ResolveBranch(branchScore.BranchDisplayName)))
                        .Where(item=>item.Branch is not null)
                        .GroupBy(item=>item.Branch!.WideBranchId)
                        .Select(group=>new WideCandidateBranchEvidence(group.First().Branch!.DisplayName,group.First().Score.EvidenceScore))
                        .ToList();
                    if(!scoredByCandidate.TryGetValue(resolved,out var existing))
                    {
                        scoredByCandidate[resolved]=score with{Name=resolved,BranchScores=normalizedScores};
                        scoredCandidateOrder.Add(resolved);
                        continue;
                    }
                    var merged=MergeMissingBranchScores(existing.BranchScores,normalizedScores,matrixBranches);
                    scoredByCandidate[resolved]=existing with{BranchScores=merged};
                }
            }
            // V3.11.1 Anchor Calibration: chunk-local scoring has NO shared basis — the model grades
            // each chunk relatively, so every chunk produced its own 100% "winner" per branch and the
            // merged matrix carried several fabricated per-branch maxima (multiple 100%s on the same
            // Safety branch). The top interpretive-support candidates now ride along in EVERY chunk as
            // shared anchors; each later chunk's branch scores are rescaled so its anchor scores align
            // with the reference chunk's anchor scores, giving all chunks one common scoring basis.
            // Anchors are scored once (merge dedupes on resolved identity), never re-admitted twice.
            var anchorCandidates=candidateNames.Take(Math.Min(3,candidateNames.Length)).ToArray();
            var anchorNames=new HashSet<string>(anchorCandidates.Select(anchor=>anchor.Name),StringComparer.OrdinalIgnoreCase);
            // Reference anchor branch scores from the FIRST chunk that returns them.
            var anchorReference=new Dictionary<string,Dictionary<string,decimal>>(StringComparer.OrdinalIgnoreCase);
            List<WideCandidateScore> CalibrateChunk(List<WideCandidateScore> chunkScores)
            {
                if(chunkScores.Count==0)return chunkScores;
                var chunkAnchors=chunkScores
                    .Select(score=>(Score:score,Resolved:ResolveCandidateName(score.Name)))
                    .Where(pair=>pair.Resolved is not null&&anchorNames.Contains(pair.Resolved))
                    .ToArray();
                if(anchorReference.Count==0)
                {
                    foreach(var(score,resolved)in chunkAnchors)
                        anchorReference[resolved!]=score.BranchScores.GroupBy(branchScore=>branchScore.BranchDisplayName,StringComparer.OrdinalIgnoreCase).ToDictionary(group=>group.Key,group=>group.First().EvidenceScore,StringComparer.OrdinalIgnoreCase);
                    return chunkScores;
                }
                // Per-branch scale = mean(reference anchor score)/mean(this chunk's anchor score).
                var scaleByBranch=new Dictionary<string,decimal>(StringComparer.OrdinalIgnoreCase);
                foreach(var branchName in chunkAnchors.SelectMany(pair=>pair.Score.BranchScores.Select(branchScore=>branchScore.BranchDisplayName)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var pairs=chunkAnchors
                        .Select(pair=>(Chunk:pair.Score.BranchScores.FirstOrDefault(branchScore=>string.Equals(branchScore.BranchDisplayName,branchName,StringComparison.OrdinalIgnoreCase))?.EvidenceScore,
                            Reference:pair.Resolved is not null&&anchorReference.TryGetValue(pair.Resolved,out var reference)&&reference.TryGetValue(branchName,out var referenceScore)?referenceScore:(decimal?)null))
                        .Where(pair=>pair.Chunk is>0m&&pair.Reference is not null)
                        .ToArray();
                    if(pairs.Length==0)continue;
                    var scale=pairs.Average(pair=>pair.Reference!.Value)/pairs.Average(pair=>pair.Chunk!.Value);
                    // Only deflate — inflating non-anchor scores would fabricate strength.
                    if(scale<1m)scaleByBranch[branchName]=scale;
                }
                if(scaleByBranch.Count==0)return chunkScores;
                return chunkScores.Select(score=>
                {
                    var resolved=ResolveCandidateName(score.Name);
                    if(resolved is not null&&anchorNames.Contains(resolved))return score;
                    var rescaled=score.BranchScores.Select(branchScore=>scaleByBranch.TryGetValue(branchScore.BranchDisplayName,out var scale)
                        ?branchScore with{EvidenceScore=Math.Clamp(branchScore.EvidenceScore*scale,0,1)}
                        :branchScore).ToArray();
                    return score with{BranchScores=rescaled};
                }).ToList();
            }
            var nonAnchorPool=candidateNames.Where(candidate=>!anchorNames.Contains(candidate.Name)).ToArray();
            var matrixChunks=new List<(string Name,string? Detail)[]>();
            foreach(var chunkBody in nonAnchorPool.Chunk(12-anchorCandidates.Length))
                matrixChunks.Add(anchorCandidates.Concat(chunkBody).ToArray());
            if(matrixChunks.Count==0&&anchorCandidates.Length>0)matrixChunks.Add(anchorCandidates);
            foreach(var chunk in matrixChunks)MergeScores(CalibrateChunk(await ScoreCandidateChunkAsync(chunk)));
            var requiredBranchIds=matrixBranches.Select(branch=>branch.WideBranchId).ToHashSet();
            // A cell the model explicitly declared insufficient (null) counts as ANSWERED for coverage: it is
            // not re-asked, because a re-ask would only pressure the model into inventing support.
            HashSet<Guid> AnsweredBranchIds(string candidateName,WideCandidateScore score)
            {
                var answered=score.BranchScores.Select(branchScore=>ResolveBranch(branchScore.BranchDisplayName)?.WideBranchId).Where(branchId=>branchId is not null).Select(branchId=>branchId!.Value).ToHashSet();
                if(insufficientCells.TryGetValue(candidateName,out var declared))answered.UnionWith(declared);
                return answered;
            }
            var incompleteCandidates=candidateNames.Where(candidate=>
            {
                if(!scoredByCandidate.TryGetValue(candidate.Name,out var score))return true;
                return !requiredBranchIds.IsSubsetOf(AnsweredBranchIds(candidate.Name,score));
            }).ToArray();
            foreach(var recoveryChunk in incompleteCandidates.Chunk(12))
            {
                var missingBranches=recoveryChunk.SelectMany(candidate=>
                {
                    if(!scoredByCandidate.TryGetValue(candidate.Name,out var score))return matrixBranches;
                    var returnedBranchIds=AnsweredBranchIds(candidate.Name,score);
                    return matrixBranches.Where(branch=>!returnedBranchIds.Contains(branch.WideBranchId));
                }).DistinctBy(branch=>branch.WideBranchId).ToArray();
                if(missingBranches.Length>0)MergeScores(await ScoreCandidateChunkAsync(recoveryChunk,missingBranches));
            }
            var scoredCandidates=scoredCandidateOrder.Select(name=>scoredByCandidate[name]).ToList();
            var proposal=new WideCandidateScoringProposal(scoredCandidates);
            if(proposal.Candidates is not{Count:>0})return [];
            static decimal InterpretationWeight(WideBranchRecord branch)=>BranchAllocationWeight(branch);
            var rfnBranchWeights=CompileRfnGlobalBranchWeights(survivors.Concat(childBranches).ToArray(),branches.Concat(childBranches).ToArray());
            if(rfnBranchWeights.Count==0)return [];
            var metricScores=CompileMetricNormalizedScores(candidateNames,matrixBranches,externalKnowledge);
            var entries=new List<(WideCandidateRecord Record,bool SupportExcluded,decimal RawComposite)>();
            var evidenceConfidences=new Dictionary<string,decimal>(StringComparer.OrdinalIgnoreCase);
            // V3.5: per-candidate roll-up disclosure (parent dimension -> direct score + child scores).
            var rollUpDisclosures=new Dictionary<string,Dictionary<string,(decimal Direct,IReadOnlyCollection<WideCandidateChildScoreDto> Children)>>(StringComparer.OrdinalIgnoreCase);
            // V2.9.3 admission provenance per candidate: mode, interpretive-dimension support,
            // independent-host support, and the total support credited at admission time.
            var admissionInfo=new Dictionary<string,(string Mode,int Interpretive,int Hosts,int Total)>(StringComparer.OrdinalIgnoreCase);
            // V2.9.4 support tier per candidate (STRONG/MODERATE/LIMITED) for transparent disclosure.
            var supportTiers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            // RELIABLE Cs SOURCE — interpretive-result linkage. The Candidate × Branch matrix pass resolves
            // each returned cell back onto an axis via ResolveBranch (fuzzy display-name match), which returns
            // null on any paraphrase/truncation and SILENTLY DROPS that dimension. The Interpretive Results,
            // however, already carry the Cs STRUCTURALLY bound to its branch: each WideInterpretiveResultDto is
            // one branch (with its resolved LevelNumber) and each Item is (candidate, Score=Cs). We build a
            // deterministic (candidateName → branchId → Cs) lookup from that object graph so any dimension the
            // matrix failed to resolve is recovered from the interpretive Cs that was never ambiguous. Nothing
            // is fabricated: every value is the normalized Score the interpretive pass already produced.
            var interpretiveCsByCandidate=new Dictionary<string,Dictionary<Guid,decimal>>(StringComparer.OrdinalIgnoreCase);
            foreach(var result in interpretiveResults)
            {
                var resultBranch=ResolveBranch(result.BranchDisplayName);
                if(resultBranch is null)continue;
                foreach(var interpretiveItem in result.Items)
                {
                    if(interpretiveItem.Score is not { } itemScore)continue;
                    var itemName=ResolveCandidateName(interpretiveItem.Name);
                    if(itemName is null)continue;
                    var byBranch=interpretiveCsByCandidate.TryGetValue(itemName,out var existing)?existing:interpretiveCsByCandidate[itemName]=new Dictionary<Guid,decimal>();
                    if(!byBranch.ContainsKey(resultBranch.WideBranchId))byBranch[resultBranch.WideBranchId]=Math.Clamp(itemScore,0,1);
                }
            }
            // V3.6 pass 1: resolve each candidate's direct + child scores and rolled-up effective
            // dimension scores. Composites are computed in pass 2, AFTER cross-candidate contrast
            // normalization, because the confidence-weighted roll-up (a mean of sub-scores) compresses
            // per-dimension differences between candidates and flattens the final ranking.
            var prepared=proposal.Candidates.Select(candidate=>
            {
                var candidateId=Guid.NewGuid();
                var resolvedName=ResolveCandidateName(candidate.Name);
                if(resolvedName is null)return null;
                // V3.5: split resolved scores into parent-dimension scores and child sub-criterion scores.
                var directScores=new Dictionary<Guid,decimal>();
                var childScoresByParent=new Dictionary<Guid,List<(WideBranchRecord Child,decimal Score)>>();
                foreach(var score in candidate.BranchScores??[])
                {
                    var branch=ResolveBranch(score.BranchDisplayName);
                    if(branch is null)continue;
                    // V3.10.5: a trusted deterministic metric (tightened branch gate + unit-aware
                    // extraction + ≥2 independent hosts) is BLENDED 50/50 with the model's evidence
                    // judgment instead of replacing it — the metric grounds the score while the LLM
                    // signal prevents min-max normalization artifacts (0%/100%) from dominating.
                    var llmScore=Math.Clamp(score.EvidenceScore,0,1);
                    var priorScore=metricScores.TryGetValue(resolvedName,out var candidateMetrics)&&candidateMetrics.TryGetValue(branch.WideBranchId,out var metricScore)?Math.Clamp(0.5m*metricScore+0.5m*llmScore,0,1):llmScore;
                    // Evidence-gated Cs: the (metric-blended) model prior shrunk toward the branch's measured
                    // evidence support in proportion to admitted-evidence volume. No admitted evidence → prior.
                    var clamped=WideCandidateBranchScoring.GatedCs(priorScore,branch.EvidenceSupport,branch.EvidenceCount);
                    if(branch.ParentWideBranchId is not null&&childrenByParent.Contains(branch.ParentWideBranchId.Value)&&!scoringBranchIds.Contains(branch.WideBranchId))
                    {
                        var list=childScoresByParent.TryGetValue(branch.ParentWideBranchId.Value,out var existing)?existing:childScoresByParent[branch.ParentWideBranchId.Value]=[];
                        if(!list.Any(entry=>entry.Child.WideBranchId==branch.WideBranchId))list.Add((branch,clamped));
                        continue;
                    }
                    if(!directScores.ContainsKey(branch.WideBranchId))directScores[branch.WideBranchId]=clamped;
                }
                // Interpretive-Cs gap fill: for every scoreable axis the matrix pass did NOT resolve a direct
                // cell onto (ResolveBranch miss / omitted echo), recover the Cs from the interpretive-result
                // linkage where the candidate's score for that exact branch is already structurally bound. This
                // reliably ties the Cs to L1/L2/L3 by branch id instead of re-matching display names, so a
                // paraphrased dimension no longer silently vanishes from the candidate's scored axes.
                // Interpretive-Cs blend + gap fill: the interpretive-result linkage carries each candidate's
                // Cs STRUCTURALLY bound to its branch id (never ambiguous). For an axis the matrix pass DID
                // resolve a direct cell onto, the interpretive Cs is BLENDED 50/50 with that direct score so the
                // structurally-bound interpretive signal reinforces (and stabilizes) the matrix judgment. For an
                // axis the matrix pass did NOT resolve (ResolveBranch miss / omitted echo), the interpretive Cs
                // recovers the dimension outright. Nothing is fabricated: every value is the normalized interpretive
                // Score already produced, and the blend stays bounded in [0,1] and never lowers the admission gate.
                // A cell the matrix explicitly declared insufficient is NOT gap-filled: the interpretive Cs
                // may blend into an assessed cell, but it never substitutes for a declared-insufficient one.
                var declaredInsufficient=insufficientCells.TryGetValue(resolvedName,out var declaredSet)?declaredSet:[];
                if(interpretiveCsByCandidate.TryGetValue(resolvedName,out var interpretiveCs))
                    foreach(var branch in branches)
                        if(interpretiveCs.TryGetValue(branch.WideBranchId,out var cs))
                        {
                            if(directScores.TryGetValue(branch.WideBranchId,out var existingDirect))
                                directScores[branch.WideBranchId]=Math.Clamp(0.5m*existingDirect+0.5m*cs,0,1);
                            else if(!declaredInsufficient.Contains(branch.WideBranchId))
                                directScores[branch.WideBranchId]=cs;
                        }
                // V3.5 Hierarchical Roll-Up: each parent dimension's effective score blends the model's
                // direct parent-level judgment with the confidence-weighted mean of its scored children
                // (50/50). Children carry the narrowed specifics; the direct score keeps the holistic
                // judgment and protects against missing child echoes. Each dimension still counts ONCE
                // in the composite, so the hierarchy informs the score without double counting.
                var effectiveByBranch=new Dictionary<Guid,decimal>();
                var childRows=new List<WideCandidateBranchScoreRecord>();
                var childDisclosure=new Dictionary<string,(decimal Direct,IReadOnlyCollection<WideCandidateChildScoreDto> Children)>(StringComparer.OrdinalIgnoreCase);
                foreach(var branch in branches)
                {
                    if(!directScores.TryGetValue(branch.WideBranchId,out var direct))continue;
                    var effective=direct;
                    if(childScoresByParent.TryGetValue(branch.WideBranchId,out var children)&&children.Count>0)
                    {
                        var weightTotal=children.Sum(entry=>InterpretationWeight(entry.Child));
                        var rollUp=weightTotal<=0?children.Average(entry=>entry.Score):children.Sum(entry=>InterpretationWeight(entry.Child)*entry.Score)/weightTotal;
                        effective=Math.Clamp(.5m*direct+.5m*rollUp,0,1);
                        childDisclosure[branch.DisplayName]=(direct,children.Select(entry=>new WideCandidateChildScoreDto(entry.Child.DisplayName,entry.Score,entry.Child.PoloxiConfidence)).ToArray());
                        // Persist child scores so the roll-up is auditable per candidate.
                        foreach(var(child,childScore)in children)childRows.Add(new(Guid.NewGuid(),candidateId,child.WideBranchId,request.TenantId,child.DisplayName,childScore));
                    }
                    effectiveByBranch[branch.WideBranchId]=effective;
                }
                // Matrix-completion guard: an admitted candidate whose LLM-returned cells could NOT be
                // resolved back onto ANY axis branch (echo-name mismatch, truncated/omitted response)
                // previously produced an EMPTY Effective map, so the Overview showed "0 scored dimensions"
                // and a 0% composite even though real scoring axes exist. Rather than drop the candidate to
                // a false zero, deterministically score it against EVERY axis: use the candidate's evidence
                // signal for that branch when present, otherwise the branch's own interpretation prior as a
                // DISCLOSED neutral baseline. Nothing is fabricated - evidence confidence still derives from
                // hosts/coverage separately, so a zero-evidence run stays UNVERIFIED. A cell the matrix
                // explicitly declared insufficient is NOT baselined: it stays absent (insufficient), never prior.
                if(effectiveByBranch.Count==0)
                {
                    foreach(var branch in branches)
                    {
                        if(declaredInsufficient.Contains(branch.WideBranchId))continue;
                        var signal=ComputeCandidateBranchSignal(resolvedName,branch,externalKnowledge);
                        var baseline=branch.InterpretationPrior>0?branch.InterpretationPrior:branch.PoloxiConfidence>0?branch.PoloxiConfidence:0.5m;
                        effectiveByBranch[branch.WideBranchId]=Math.Clamp(signal>0m?signal:baseline,0,1);
                    }
                }
                return new{Candidate=candidate,CandidateId=candidateId,ResolvedName=resolvedName,Effective=effectiveByBranch,ChildRows=childRows,Disclosure=childDisclosure};
            }).Where(item=>item is not null).Select(item=>item!).ToList();
            // V3.6 Fix B — per-dimension contrast normalization: rolled-up dimension scores regress
            // toward the mean (averaging many sub-scores compresses spread), which made POLOXI's final
            // ranking collapse toward the unweighted mention baseline. For each dimension scored by 2+
            // candidates, deviations from the cross-candidate mean are amplified by a fixed gain
            // (order-preserving, mean-preserving, clamped to 0..1) so real differences between
            // candidates stay visible in the composite. Child scores are never altered — only the
            // parent-dimension score that feeds the composite.
            const decimal ContrastGain=1.6m;
            foreach(var branch in branches)
            {
                var scored=prepared.Where(entry=>entry.Effective.ContainsKey(branch.WideBranchId)).ToArray();
                if(scored.Length<2)continue;
                var mean=scored.Average(entry=>entry.Effective[branch.WideBranchId]);
                foreach(var entry in scored)
                    entry.Effective[branch.WideBranchId]=Math.Clamp(mean+(entry.Effective[branch.WideBranchId]-mean)*ContrastGain,0,1);
            }
            foreach(var item in prepared)
            {
                var candidate=item.Candidate;
                var candidateId=item.CandidateId;
                var resolvedName=item.ResolvedName;
                var childDisclosure=item.Disclosure;
                var scores=new List<WideCandidateBranchScoreRecord>(item.ChildRows);
                var scoreByBranch=item.Effective.ToDictionary(entry=>entry.Key,entry=>entry.Value);
                foreach(var childScore in item.ChildRows)
                    if(!scoreByBranch.ContainsKey(childScore.WideBranchId))scoreByBranch[childScore.WideBranchId]=childScore.EvidenceScore;
                var composite=0m;
                foreach(var branch in branches)
                {
                    if(!item.Effective.TryGetValue(branch.WideBranchId,out var effective))continue;
                    scores.Add(new(Guid.NewGuid(),candidateId,branch.WideBranchId,request.TenantId,branch.DisplayName,effective));
                }
                // POLOXI final-candidate formula — membership-renormalized weighted average (Option 1).
                // The composite is a weighted MEAN over ONLY the dimensions this candidate was actually scored
                // on (its membership set S_C), not a weighted SUM over the full branch universe. Formula:
                //     composite(C) = Σ_{b∈S_C} w_b·s_{C,b}  /  Σ_{b∈S_C} w_b
                // where w_b is the RFN global branch weight and s_{C,b} the candidate's effective score on b.
                // Why a MEAN, not a SUM: the RFN weights normalize to 1 over the ENTIRE branch universe, but a
                // candidate only covers a subset. Summing multiplies a full-coverage weight vector by a partial
                // score vector, which (a) collapses to 0 when the scored ids miss the RFN keys, and (b) makes
                // composites non-comparable — a candidate "present in 2 L1s" is penalized versus one "present in
                // 4 L1s" purely for missing membership, not for being worse. Renormalizing over S_C makes every
                // candidate a true 0..1 weighted average over its own dimensions, so candidates appearing under
                // different numbers of L1s are directly comparable. When no RFN weight covers S_C (synthesized/
                // recovered axes, degenerate weights), fall back to equal weights over S_C so real scored
                // dimensions still produce a real score. Nothing is fabricated — every s_{C,b} is a per-dimension
                // score the matrix or interpretive linkage already produced. Coverage weakness (how much of the
                // full axis set the candidate covers) is DISCLOSED separately below, never folded into the score
                // as a silent zero-pad. This realizes the roll-up rule all the way up: children → parent via the
                // confidence-weighted mean in pass 1, then sibling L1s → candidate via this weighted mean.
                var membership=item.Effective.ToArray();
                if(membership.Length>0)
                {
                    var membershipWeight=membership.Sum(entry=>rfnBranchWeights.TryGetValue(entry.Key,out var w)&&w>0m?w:0m);
                    composite=membershipWeight>0m
                        ?membership.Sum(entry=>(rfnBranchWeights.TryGetValue(entry.Key,out var w)&&w>0m?w:0m)*entry.Value)/membershipWeight
                        :membership.Average(entry=>entry.Value);
                }
                // V2.1 Candidate Evidence Coverage: the fraction of the full scoreable-axis weight this
                // candidate was actually scored on. With the membership-renormalized composite above, coverage
                // is NO LONGER implicitly folded into the score (the mean is over S_C only), so it is reported
                // as an explicit, disclosed factor — thin coverage is surfaced transparently via Evidence
                // confidence rather than silently penalizing the quality score with a zero-pad.
                var coveredWeight=scoreByBranch.Where(entry=>rfnBranchWeights.ContainsKey(entry.Key)).Sum(entry=>rfnBranchWeights[entry.Key]);
                var coverage=Math.Clamp(coveredWeight,0,1);
                // Disposition differentiation (primary matrix path). A legal disposition that the matrix DID
                // score must still be run through the archetype element gate + DB-backed directional vectors,
                // exactly like the matrix-omission recovery path below. Otherwise the plain membership-weighted
                // mean above scores legally opposite outcomes (grant/deny/defense/settlement) against the SAME
                // element vector and collapses them to one identical composite on a low-evidence EVALUATE run
                // (the observed 0.554 tie). Fail-soft: non-disposition candidates keep the mean unchanged.
                var dispositionElementScores=branches
                    .Where(branch=>item.Effective.ContainsKey(branch.WideBranchId))
                    .Select(branch=>(Branch:branch,Score:item.Effective[branch.WideBranchId]))
                    .ToArray();
                var dispositionComposite=TryComputeDispositionComposite(resolvedName,dispositionElementScores,rfnBranchWeights);
                if(dispositionComposite is{}dispo)
                    composite=dispo.Composite;
                if(configuration.EnableGuardrailPenalty)
                    composite*=ComputeGuardrailPenalty(branches,item.Effective,configuration,queryContract);
                // V2.6 separation of concerns: the coverage-scaled dimension composite IS the candidate's
                // QUALITY ("how good is it?"). Evidence weakness must not rewrite quality — the V2.5
                // independent-source diversity now feeds EVIDENCE CONFIDENCE ("how well can we support
                // that claim?") instead of discounting the composite. Ranking follows quality; confidence
                // in the ranking is reported separately and rolls up into Decision Confidence.
                var distinctHosts=CountDistinctSourceHosts(resolvedName,externalKnowledge);
                var diversityFactor=distinctHosts<=1?.70m:Math.Min(1m,.70m+.15m*(distinctHosts-1));
                var evidenceConfidence=Math.Clamp(diversityFactor*(.5m+.5m*coverage),0,1);
                // Constraint Engine: violators score 0 and carry the reason; they remain visible as PRUNED.
                var violates=candidate.ViolatesConstraint;
                var violationReason=candidate.ConstraintViolationReason?.Trim();
                // V2.3 candidate admission, upgraded to V2.9.4 TIERED admission and V3.10 MERIT-BASED
                // admission: the requested result count is honored whenever enough plausible,
                // evidence-backed candidates exist; weaker-but-valid candidates are admitted with a
                // disclosed lower support tier instead of being silently dropped. V3.10 replaces the
                // raw mention-count arithmetic with merit signals:
                //   EEA - exclusive hosts (sources discussing ONLY this candidate) are worth more
                //         than shared listicle mentions and can restore a tier on their own;
                //   FD  - a token-subset fragment of another candidate with zero exclusive evidence
                //         is a name fragment, excluded with the dominating name disclosed;
                //   SB  - the scoring model's isEntityOfRequestedKind=false demotes the tier one
                //         level (untrusted signal - it never hard-excludes alone; strong evidence
                //         still admits). Zero-support names remain excluded; nothing is invented.
                var support=dimensionSupport.GetValueOrDefault(resolvedName);
                var interpretiveCount=interpretiveSupport.GetValueOrDefault(resolvedName);
                var exclusiveHosts=exclusiveHostCounts.GetValueOrDefault(resolvedName);
                var combinedSupport=interpretiveCount+distinctHosts+exclusiveHosts;
                var admissionMode=support>=requiredSupport?"NORMAL":"RECOVERY";
                // V3.10.5 Candidate Recall Floor: corpus support remains preferred, but a concrete entity
                // appearing across multiple independent interpretation dimensions is not silently removed
                // just because snippet substring matching missed its name. It may compete as MODERATE at
                // most without corpus hosts; zero-support names are still excluded.
                var hasCorpusSupport=distinctHosts>0||exclusiveHosts>0;
                var hasCrossInterpretiveSupport=interpretiveCount>=requiredSupport;
                // R2 legal-decision admission: a competing legal DISPOSITION is an enumerated outcome the
                // tribunal could reach, not a corpus entity that must be independently attested by sources.
                // The named-entity admission gates below (corpus-host requirement, isEntityOfRequestedKind,
                // HasNamedEntityAdmissionSupport) are built for entity ranking and would hard-exclude every
                // disposition on a zero-evidence run, collapsing 5 proposals to 0 accepted and preventing
                // the Candidate x Branch competition from ever executing. On a legal EVALUATE run a genuine
                // disposition is admitted so the competition runs; evidence confidence still comes from
                // hosts/coverage (0 here), so the determinacy gate keeps the run UNVERIFIED - no verified
                // winner, no evidence-based ranking presented as established.
                var isDispositionCandidate=IsLegalDecisionEvaluationRun&&IsDecisionOutcomeCandidate(resolvedName);
                // The scoring model evaluates every candidate against the NAMED_ENTITY kind and flags a legal
                // disposition as violatesConstraint=true because an enumerated outcome pathway is not a concrete
                // real-world named entity. That named-entity-kind constraint is the WRONG gate for a legal
                // EVALUATE run (see the R2 note below): a genuine disposition is an enumerated tribunal outcome,
                // not a corpus entity that must be attested. Clearing the model's kind-based constraint lets the
                // disposition enter the Candidate x Branch competition; evidence confidence is still established
                // separately from hosts/coverage, so the determinacy gate keeps the run UNVERIFIED and no verified
                // winner is ever claimed. Any non-kind constraint (e.g. explicit safety/exclusion) is preserved.
                if(isDispositionCandidate&&violates&&!candidate.IsEntityOfRequestedKind)
                {
                    violates=false;
                    violationReason=null;
                }
                var supportTier=!hasCorpusSupport&&!hasCrossInterpretiveSupport&&!isDispositionCandidate?null
                    :hasCorpusSupport&&(support>=requiredSupport||exclusiveHosts>=2)?"STRONG"
                    :combinedSupport>=requiredSupport||exclusiveHosts>=1?"MODERATE"
                    :hasCrossInterpretiveSupport?"MODERATE"
                    :combinedSupport>=1?"LIMITED"
                    :null;
                // A disposition with no corpus/interpretive attestation still competes, but at LIMITED tier
                // so it can never masquerade as strongly supported on a zero-evidence run.
                if(isDispositionCandidate&&supportTier is null)supportTier="LIMITED";
                // Entity-role gate: a criterion/category/methodology proposal cannot be admitted by
                // shared listicle mentions. Exclusive evidence discussing this exact candidate can
                // override the untrusted model classification, preventing the model from hard-rejecting
                // a genuinely attested entity while keeping methodology labels out of the ranking.
                if(supportTier is not null&&!isDispositionCandidate&&!candidate.IsEntityOfRequestedKind&&exclusiveHosts==0)
                    supportTier=null;
                // V3.11.2 Interpretive-Absence Damping: a candidate appearing in ZERO interpretation
                // results is evidence-discovered only — it was never independently proposed by any
                // interpretation dimension. It stays admitted (evidence attests it exists), but it
                // cannot claim STRONG support and its composite is damped so it cannot outrank
                // interpretation-backed candidates on near-tied quality scores. Disclosed, not removed.
                if(supportTier=="STRONG"&&interpretiveCount==0)supportTier="MODERATE";
                if(interpretiveCount==0)composite*=.85m;
                if(supportTier is not null&&!isDispositionCandidate&&!HasNamedEntityAdmissionSupport(resolvedName,queryContract,interpretiveCount,distinctHosts,exclusiveHosts,requiredSupport))
                    supportTier=null;
                var supportExcluded=false;
                if(!violates&&dominatedFragments.TryGetValue(resolvedName,out var dominator))
                {
                    supportExcluded=true;
                    supportTier=null;
                    violates=true;
                    violationReason=$"Name fragment of '{dominator}': no evidence host discusses it independently.";
                }
                else if(!violates&&supportTier is null)
                {
                    supportExcluded=true;
                    violates=true;
                    violationReason=candidate.IsEntityOfRequestedKind
                        ?$"No credible support: appears in {interpretiveCount} of {interpretiveResults.Count} interpretation dimensions, {distinctHosts} evidence hosts, {exclusiveHosts} exclusively."
                        :$"Not an entity of the requested kind and no credible support ({distinctHosts} evidence hosts, {exclusiveHosts} exclusive).";
                }
                entries.Add((new(candidateId,executionId,request.TenantId,Truncate(resolvedName,300)!,Truncate(candidate.Detail?.Trim(),1000),violates?0m:Math.Clamp(composite,0,1),0,violates,Truncate(violationReason,400),scores),supportExcluded,Math.Clamp(composite,0,1)));
                evidenceConfidences[resolvedName]=evidenceConfidence;
                rollUpDisclosures[resolvedName]=childDisclosure;
                admissionInfo[resolvedName]=(supportTier is null?"EXCLUDED":admissionMode,interpretiveCount,distinctHosts,Math.Max(support,combinedSupport));
                supportTiers[resolvedName]=supportTier??"EXCLUDED";
            }
            // Pool-coverage transparency + explicit Top-N contract: a pool candidate the scoring model
            // never echoed (or whose echo could not be resolved back to a supplied name) previously became
            // a rank-0 ruled-out row automatically. That made "top 10" a best-effort hint even when the
            // deterministic pool still contained credible, supported entities. When the user requested a
            // count, use a conservative deterministic completion score for supported unscored candidates so
            // the request is satisfied whenever enough valid candidates exist. Unsupported names still stay
            // ruled out with an explicit reason; nothing is invented.
            var scoredNames=entries.Select(entry=>entry.Record.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var validScoredCount=entries.Count(entry=>!entry.Record.IsConstraintViolation);
            var neededForContract=Math.Max(0,finalCount-validScoredCount);
            var candidateSignals=neededForContract>0?ComputeCandidateSignals(poolNames,[],externalKnowledge):new Dictionary<string,decimal>(StringComparer.OrdinalIgnoreCase);
            foreach(var(name,_)in candidateNames)
            {
                if(scoredNames.Contains(Truncate(name,300)!))continue;
                var candidateId=Guid.NewGuid();
                var distinctHosts=CountDistinctSourceHosts(name,externalKnowledge);
                var exclusiveHosts=exclusiveHostCounts.GetValueOrDefault(name);
                var interpretiveCount=interpretiveSupport.GetValueOrDefault(name);
                var support=dimensionSupport.GetValueOrDefault(name);
                var combinedSupport=interpretiveCount+distinctHosts+exclusiveHosts;
                var hasCorpusSupport=distinctHosts>0||exclusiveHosts>0;
                var hasCrossInterpretiveSupport=interpretiveCount>=requiredSupport;
                var supportTier=!hasCorpusSupport&&!hasCrossInterpretiveSupport?null
                    :hasCorpusSupport&&(support>=requiredSupport||exclusiveHosts>=2)?"STRONG"
                    :combinedSupport>=requiredSupport||exclusiveHosts>=1?"MODERATE"
                    :hasCrossInterpretiveSupport?"MODERATE"
                    :combinedSupport>=1?"LIMITED"
                    :null;
                if(neededForContract>0&&supportTier is not null&&!dominatedFragments.ContainsKey(name)&&IsValidCandidateForContract(name,queryContract)&&HasNamedEntityAdmissionSupport(name,queryContract,interpretiveCount,distinctHosts,exclusiveHosts,requiredSupport))
                {
                    // Deterministic completion is intentionally conservative: it is only used for pool
                    // candidates that missed the LLM matrix response. Scores are branch-specific and
                    // evidence-derived; an omitted candidate cannot receive one uniform quality score across
                    // every dimension merely because it was mentioned in retrieved text.
                    var fallbackScorePairs=branches
                        .Select(branch=>(Branch:branch,Score:ComputeCandidateBranchSignal(name,branch,externalKnowledge)))
                        .Where(item=>item.Score>0m)
                        .ToArray();
                    if(fallbackScorePairs.Length==0)continue;
                    var scoreByBranch=fallbackScorePairs.ToDictionary(item=>item.Branch.WideBranchId,item=>item.Score);
                    var weightedQuality=rfnBranchWeights.Where(weight=>scoreByBranch.ContainsKey(weight.Key)).Sum(weight=>weight.Value*scoreByBranch[weight.Key]);
                    var coveredWeight=rfnBranchWeights.Where(weight=>scoreByBranch.ContainsKey(weight.Key)).Sum(weight=>weight.Value);
                    var coverage=Math.Clamp(coveredWeight,0,1);
                    var supportRatio=Math.Clamp((decimal)Math.Min(combinedSupport,Math.Max(requiredSupport,1))/Math.Max(requiredSupport,1),0m,1m);
                    var composite=Math.Clamp(weightedQuality*coverage,0m,.75m);
                    var fallbackScores=fallbackScorePairs.Select(item=>new WideCandidateBranchScoreRecord(Guid.NewGuid(),candidateId,item.Branch.WideBranchId,request.TenantId,item.Branch.DisplayName,item.Score)).ToArray();
                    entries.Add((new(candidateId,executionId,request.TenantId,Truncate(name,300)!,"Admitted by deterministic Top-N completion from retrieved evidence and interpretive support; the scoring model omitted this candidate from the matrix response.",composite,0,false,null,fallbackScores),false,composite));
                    evidenceConfidences[name]=Math.Clamp((distinctHosts<=1?.55m:Math.Min(1m,.55m+.15m*(distinctHosts-1)))*supportRatio,0m,1m);
                    admissionInfo[name]=("TOP_N_COMPLETION",interpretiveCount,distinctHosts,Math.Max(support,combinedSupport));
                    supportTiers[name]=supportTier;
                    neededForContract--;
                    continue;
                }
                // Legal-disposition matrix-omission recovery: a registered competing disposition is an
                // enumerated outcome the tribunal could reach, not a corpus entity that must be independently
                // attested. On a zero-evidence legal EVALUATE run it carries no interpretive-item name, no
                // evidence host, and ComputeCandidateBranchSignal returns 0, so the named-entity Top-N gate
                // above never fires and the candidate fell to a FALSE ZERO "Not scored" constraint row even
                // though real scoring axes (branch interpretation priors / structurally-bound interpretive Cs)
                // exist. This is the SAME deterministic baseline the first loop's Matrix-completion guard uses
                // (branch InterpretationPrior -> PoloxiConfidence -> 0.5): materialize a per-branch score for
                // every scoreable axis so the disposition competes at LIMITED tier instead of collapsing to 0.
                // Evidence confidence stays low and the determinacy gate keeps the run UNVERIFIED, so no verified
                // winner is ever claimed. Strictly gated to a legal EVALUATE run + a genuine disposition.
                if(!dominatedFragments.ContainsKey(name)&&IsLegalDecisionEvaluationRun&&IsDecisionOutcomeCandidate(name)&&branches.Length>0)
                {
                    var interpretiveCsForDisposition=interpretiveCsByCandidate.TryGetValue(name,out var dispoCs)?dispoCs:null;
                    var dispositionScores=branches
                        .Select(branch=>
                        {
                            var signal=ComputeCandidateBranchSignal(name,branch,externalKnowledge);
                            var cs=interpretiveCsForDisposition is not null&&interpretiveCsForDisposition.TryGetValue(branch.WideBranchId,out var branchCs)?branchCs:0m;
                            var baseline=branch.InterpretationPrior>0?branch.InterpretationPrior:branch.PoloxiConfidence>0?branch.PoloxiConfidence:0.5m;
                            var effective=signal>0m?signal:cs>0m?cs:baseline;
                            return(Branch:branch,Score:Math.Clamp(effective,0,1));
                        })
                        .ToArray();
                    var dispositionArchetype=ClassifyDispositionArchetype(name);
                    var dispositionResult=TryComputeDispositionComposite(name,dispositionScores,rfnBranchWeights);
                    var(gatedComposite,archetypeLabel,gateRationale)=ComputeGatedDispositionComposite(dispositionArchetype,dispositionScores,rfnBranchWeights);
                    var dispoComposite=Math.Clamp(dispositionResult?.Composite??gatedComposite,0m,.75m);
                    var directionRationale=dispositionResult?.Rationale??gateRationale;
                    var dispositionRows=dispositionScores.Select(item=>new WideCandidateBranchScoreRecord(Guid.NewGuid(),candidateId,item.Branch.WideBranchId,request.TenantId,item.Branch.DisplayName,item.Score)).ToArray();
                    entries.Add((new(candidateId,executionId,request.TenantId,Truncate(name,300)!,$"Registered competing legal disposition scored by LPI element gate [{archetypeLabel}: {directionRationale}] against the decision-factor axes; the scoring model omitted this candidate from the matrix response. Evidence confidence is established separately.",dispoComposite,0,false,null,dispositionRows),false,dispoComposite));
                    evidenceConfidences[name]=Math.Clamp((distinctHosts<=1?.40m:Math.Min(1m,.40m+.15m*(distinctHosts-1))),0m,1m);
                    admissionInfo[name]=("DISPOSITION_AXIS_SCORING",interpretiveCount,distinctHosts,Math.Max(support,combinedSupport));
                    supportTiers[name]="LIMITED";
                    continue;
                }
                var reason=dominatedFragments.TryGetValue(name,out var dominator)
                    ?$"Name fragment of '{dominator}': no evidence host discusses it independently."
                    :"Not scored: the scoring model did not return a resolvable score for this candidate in the Candidate \u00D7 Branch matrix.";
                entries.Add((new(candidateId,executionId,request.TenantId,Truncate(name,300)!,null,0m,0,true,reason,[]),true,0m));
                supportTiers[name]="EXCLUDED";
                admissionInfo[name]=("EXCLUDED",interpretiveCount,distinctHosts,Math.Max(support,combinedSupport));
            }
            // V2.9.4 rule: POLOXI honors the requested Top N whenever enough plausible, evidence-backed
            // candidates exist — weaker-but-valid candidates compete with a disclosed lower support
            // tier. Only zero-support names and constraint violators are excluded; POLOXI never invents
            // candidates and never hides evidence weakness to fill a count.
            // V3.10.6: excluded names and constraint violators NEVER occupy Top N slots — they are
            // dropped from the final ranking entirely instead of filling the requested count with 0%
            // rows. Admitted candidates rank by composite quality FIRST; support tier remains an
            // evidence-confidence tie-breaker. This keeps interpretation/result quality from being
            // overridden by source-count tiering while still disclosing weaker support.
            static int TierRank(string? tier)=>tier switch{"STRONG"=>3,"MODERATE"=>2,"LIMITED"=>1,_=>0};
            var ranked=entries
                .Where(entry=>!entry.Record.IsConstraintViolation)
                .OrderByDescending(entry=>entry.Record.CompositeScore)
                .ThenByDescending(entry=>TierRank(supportTiers.GetValueOrDefault(entry.Record.DisplayName)))
                .Take(finalCount)
                .Select((entry,index)=>entry.Record with{RankNumber=index+1}).ToArray();
            // Ruled-out transparency: excluded candidates (constraint violators, zero-support names,
            // dominated fragments) never occupy Top N slots, but they are returned as rank-0 PRUNED
            // rows carrying their exclusion reason so the caller/UI can disclose WHY each interpretive
            // candidate did not survive. Every downstream consumer already filters on
            // !IsConstraintViolation, so ranking, stability, and delivered-count semantics are unchanged.
            var ruledOut=entries
                .Where(entry=>entry.Record.IsConstraintViolation)
                .OrderByDescending(entry=>entry.RawComposite)
                .Select(entry=>entry.Record with{RankNumber=0}).ToArray();
            var persisted=ranked.Concat(ruledOut).ToArray();
            await wideRepository.SaveWideCandidatesAsync(persisted,request.UserId,cancellationToken);
            return persisted.Select(record=>
            {
                var admission=admissionInfo.GetValueOrDefault(record.DisplayName,("EXCLUDED",0,0,0));
                var disclosure=rollUpDisclosures.GetValueOrDefault(record.DisplayName);
                var parentScores=record.BranchScores.Where(score=>scoringBranchIds.Contains(score.WideBranchId)).ToArray();
                var readiness=ResolveEssentialEvidenceReadiness(record.DisplayName);
                return new WideCandidateDto(record.WideCandidateId,record.RankNumber,record.DisplayName,record.IsConstraintViolation?$"Ruled out: {record.ConstraintViolationReason}":record.Detail,record.CompositeScore,parentScores.Select(score=>
                {
                    var detail=disclosure is not null&&disclosure.TryGetValue(score.BranchDisplayName,out var info)?info:default;
                    return new WideCandidateBranchScoreDto(score.BranchDisplayName,score.EvidenceScore){DirectScore=detail.Children is{Count:>0}?detail.Direct:null,ChildScores=detail.Children??[]};
                }).ToArray())
                {
                    EvidenceCoverage=branches.Length==0?0m:Math.Clamp((decimal)parentScores.Length/branches.Length,0,1),
                    IsConstraintViolation=record.IsConstraintViolation,
                    QualityScore=record.CompositeScore,
                    EvidenceConfidence=evidenceConfidences.GetValueOrDefault(record.DisplayName),
                    AdmissionModeCode=admission.Item1,
                    InterpretiveSupportCount=admission.Item2,
                    EvidenceHostSupportCount=admission.Item3,
                    TotalSupportCount=admission.Item4,
                    SupportTierCode=supportTiers.GetValueOrDefault(record.DisplayName,"EXCLUDED"),
                    EstimatedResolutionLabel=record.EstimatedResolutionLabel,
                    EstimatedCostBand=record.EstimatedCostBand,
                    DecisionContractCode=ResolveContractCodeForCandidate(record.DisplayName),
                    EssentialEvidenceRequiredCount=readiness.Required,
                    EssentialEvidenceSatisfiedCount=readiness.Satisfied,
                    MissingEssentialEvidence=readiness.Missing,
                    IsDecisionReady=readiness.Missing.Count==0
                };
            }).ToArray();
        }
        catch(Exception)when(!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
    }

    private static readonly JsonSerializerOptions JsonOptions=new(){PropertyNameCaseInsensitive=true};

    // V2.3: case-insensitive (dimension, candidate) pair comparer for candidate-admission counting.
    private sealed class CandidateDimensionComparer:IEqualityComparer<(string BranchDisplayName,string Name)>
    {
        public bool Equals((string BranchDisplayName,string Name)x,(string BranchDisplayName,string Name)y)=>
            string.Equals(x.BranchDisplayName,y.BranchDisplayName,StringComparison.OrdinalIgnoreCase)&&string.Equals(x.Name,y.Name,StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string BranchDisplayName,string Name)obj)=>
            HashCode.Combine(obj.BranchDisplayName.ToUpperInvariant(),obj.Name.ToUpperInvariant());
    }

    private const string BranchSchemaFragment="""
    "branch": {
      "type": "object",
      "properties": {
        "branchCode": { "type": "string" },
        "displayName": { "type": "string" },
        "interpretation": { "type": "string" },
        "capabilityCode": { "type": ["string", "null"] },
        "searchText": { "type": ["string", "null"] },
        "confidence": { "type": "number" },
        "semanticType": { "type": "string", "enum": ["ALTERNATIVE", "DIMENSION"] },
        "branchRole": { "type": "string", "enum": ["HARD_CONSTRAINT", "GUARDRAIL", "PREFERENCE", "CONTEXT"] },
        "continueNarrowing": { "type": "boolean" },
        "stopReason": { "type": ["string", "null"] },
        "parentBranchCode": { "type": ["string", "null"] }
      },
      "required": ["branchCode", "displayName", "interpretation", "capabilityCode", "searchText", "confidence", "semanticType", "branchRole", "continueNarrowing", "stopReason", "parentBranchCode"],
      "additionalProperties": false
    }
""";

    private const string IntentSchema=$$"""
{
  "type": "object",
  "$defs": {
{{BranchSchemaFragment}}
  },
  "properties": {
    "conceptCode": { "type": "string" },
    "displayName": { "type": "string" },
    "ambiguityScore": { "type": "number" },
    "branches": { "type": "array", "maxItems": 12, "items": { "$ref": "#/$defs/branch" } }
  },
  "required": ["conceptCode", "displayName", "ambiguityScore", "branches"],
  "additionalProperties": false
}
""";

    private const string LevelSchema=$$"""
{
  "type": "object",
  "$defs": {
{{BranchSchemaFragment}}
  },
  "properties": {
    "branches": { "type": "array", "maxItems": 24, "items": { "$ref": "#/$defs/branch" } }
  },
  "required": ["branches"],
  "additionalProperties": false
}
""";

    private const string QueryContractSchema="""
{
  "type": "object",
  "properties": {
    "answerKind": { "type": ["string", "null"], "enum": ["ENTITY_RANKING", "CONTENT_ENUMERATION", "SINGLE_ANSWER", "TECHNICAL_RECOMMENDATION", "DIAGNOSTIC_PROCEDURE", "CLARIFICATION_REQUIRED", "RESOLUTION", null] },
    "candidateKind": { "type": ["string", "null"], "enum": ["NAMED_ENTITY", "ACTIONABLE_SOLUTION", "DIAGNOSTIC_STEP", "PROCEDURE_STEP", null] },
    "intent": { "type": ["string", "null"] },
    "targetObject": { "type": ["string", "null"] },
    "requiredTerms": { "type": "array", "maxItems": 10, "items": { "type": "string" } },
    "excludedTerms": { "type": "array", "maxItems": 10, "items": { "type": "string" } },
    "ambiguousTerms": { "type": "array", "maxItems": 10, "items": { "type": "string" } },
    "safetyRiskCode": { "type": ["string", "null"], "enum": ["NONE", "LOW", "MEDIUM", "HIGH", null] },
    "outputShape": { "type": ["string", "null"] },
    "requiresClarification": { "type": "boolean" },
    "clarificationQuestion": { "type": ["string", "null"] },
    "clarificationTarget": { "type": ["string", "null"] },
    "clarificationOptions": { "type": "array", "maxItems": 6, "items": { "type": "string" } },
    "isSafetySensitive": { "type": "boolean" },
    "entityType": { "type": ["string", "null"] },
    "geographicConstraint": { "type": ["string", "null"] },
    "requestedCount": { "type": ["integer", "null"] },
    "rankingConcept": { "type": ["string", "null"] },
    "hardConstraints": { "type": "array", "maxItems": 10, "items": { "type": "string" } },
    "ambiguousConcepts": { "type": "array", "maxItems": 6, "items": { "type": "string" } },
    "outputRequirements": { "type": "array", "maxItems": 6, "items": { "type": "string" } }
  },
  "required": ["answerKind", "candidateKind", "intent", "targetObject", "requiredTerms", "excludedTerms", "ambiguousTerms", "safetyRiskCode", "outputShape", "requiresClarification", "clarificationQuestion", "clarificationTarget", "clarificationOptions", "isSafetySensitive", "entityType", "geographicConstraint", "requestedCount", "rankingConcept", "hardConstraints", "ambiguousConcepts", "outputRequirements"],
  "additionalProperties": false
}
""";

    // V2.2 batched Information Value estimation: categorical judgments plus falsifiable candidate
    // ranking predictions, in ONE call for all eligible branches. Categories are strictly enumerated.
    private const string InformationValueSchema="""
{
  "type": "object",
  "properties": {
    "targets": {
      "type": "array",
      "maxItems": 12,
      "items": {
        "type": "object",
        "properties": {
          "branchCode": { "type": "string" },
          "uncertainty": { "type": "string", "enum": ["VERY_LOW", "LOW", "MEDIUM", "HIGH", "VERY_HIGH"] },
          "rankingImpact": { "type": "string", "enum": ["VERY_LOW", "LOW", "MEDIUM", "HIGH", "VERY_HIGH"] },
          "candidateDiscrimination": { "type": "string", "enum": ["VERY_LOW", "LOW", "MEDIUM", "HIGH", "VERY_HIGH"] },
          "evidenceAvailability": { "type": "string", "enum": ["VERY_LOW", "LOW", "MEDIUM", "HIGH", "VERY_HIGH"] },
          "novelty": { "type": "string", "enum": ["VERY_LOW", "LOW", "MEDIUM", "HIGH", "VERY_HIGH"] },
          "redundancy": { "type": "string", "enum": ["VERY_LOW", "LOW", "MEDIUM", "HIGH", "VERY_HIGH"] },
          "evidenceTarget": { "type": ["string", "null"] },
          "rationale": { "type": "string" },
          "predictedRankingChanges": {
            "type": "array",
            "maxItems": 8,
            "items": {
              "type": "object",
              "properties": {
                "candidate": { "type": "string" },
                "direction": { "type": "string", "enum": ["UP", "DOWN"] },
                "magnitude": { "type": "string", "enum": ["NONE", "LOW", "MEDIUM", "HIGH"] }
              },
              "required": ["candidate", "direction", "magnitude"],
              "additionalProperties": false
            }
          }
        },
        "required": ["branchCode", "uncertainty", "rankingImpact", "candidateDiscrimination", "evidenceAvailability", "novelty", "redundancy", "evidenceTarget", "rationale", "predictedRankingChanges"],
        "additionalProperties": false
      }
    }
  },
  "required": ["targets"],
  "additionalProperties": false
}
""";

    private const string CandidateScoringSchema="""
{
  "type": "object",
  "properties": {
    "candidates": {
      "type": "array",
      "maxItems": 25,
      "items": {
        "type": "object",
        "properties": {
          "name": { "type": "string" },
          "detail": { "type": ["string", "null"] },
          "violatesConstraint": { "type": "boolean" },
          "constraintViolationReason": { "type": ["string", "null"] },
          "isEntityOfRequestedKind": { "type": "boolean" },
          "branchScores": {
            "type": "array",
            "maxItems": 10,
            "items": {
              "type": "object",
              "properties": {
                "branchDisplayName": { "type": "string" },
                "evidenceScore": { "type": ["number", "null"] }
              },
              "required": ["branchDisplayName", "evidenceScore"],
              "additionalProperties": false
            }
          }
        },
        "required": ["name", "detail", "violatesConstraint", "constraintViolationReason", "isEntityOfRequestedKind", "branchScores"],
        "additionalProperties": false
      }
    }
  },
  "required": ["candidates"],
  "additionalProperties": false
}
""";

    private const string AnswerSchema="""
{
  "type": "object",
  "properties": {
    "answer": { "type": "string" },
    "verificationCode": { "type": "string", "enum": ["VERIFIED", "PARTIALLY_VERIFIED", "INTERPRETIVE"] },
    "confidence": { "type": "number" },
    "relevantEvidenceNumbers": { "type": "array", "maxItems": 50, "items": { "type": "integer" } },
    "externalReferences": {
      "type": "array",
      "maxItems": 6,
      "items": {
        "type": "object",
        "properties": {
          "title": { "type": "string" },
          "url": { "type": "string" },
          "source": { "type": "string" },
          "summary": { "type": "string" },
          "branchDisplayName": { "type": "string" }
        },
        "required": ["title", "url", "source", "summary", "branchDisplayName"],
        "additionalProperties": false
      }
    },
    "suggestedActions": {
      "type": "array",
      "maxItems": 5,
      "items": {
        "type": "object",
        "properties": {
          "displayName": { "type": "string" },
          "navigationRoute": { "type": "string" },
          "rationale": { "type": "string" }
        },
        "required": ["displayName", "navigationRoute", "rationale"],
        "additionalProperties": false
      }
    },
    "interpretiveResults": {
      "type": "array",
      "maxItems": 25,
      "items": {
        "type": "object",
        "properties": {
          "branchDisplayName": { "type": "string" },
          "interpretation": { "type": "string" },
          "dataVolatility": { "type": "string", "enum": ["STABLE", "TIME_SENSITIVE"] },
          "items": {
            "type": "array",
            "maxItems": 10,
            "items": {
              "type": "object",
              "properties": {
                "rankNumber": { "type": "integer" },
                "name": { "type": "string" },
                "detail": { "type": "string" },
                "score": { "type": ["number", "null"], "minimum": 0, "maximum": 1 }
              },
              "required": ["rankNumber", "name", "detail", "score"],
              "additionalProperties": false
            }
          }
        },
        "required": ["branchDisplayName", "interpretation", "dataVolatility", "items"],
        "additionalProperties": false
      }
    },
    "candidateInsights": {
      "type": "array",
      "maxItems": 10,
      "items": {
        "type": "object",
        "properties": {
          "candidateName": { "type": "string" },
          "bestFor": { "type": ["string", "null"] },
          "praisedFor": { "type": "array", "maxItems": 4, "items": { "type": "string" } },
          "watchOutFor": { "type": "array", "maxItems": 4, "items": { "type": "string" } }
        },
        "required": ["candidateName", "bestFor", "praisedFor", "watchOutFor"],
        "additionalProperties": false
      }
    }
  },
  "required": ["answer", "verificationCode", "confidence", "relevantEvidenceNumbers", "externalReferences", "suggestedActions", "interpretiveResults", "candidateInsights"],
  "additionalProperties": false
}
""";
}
