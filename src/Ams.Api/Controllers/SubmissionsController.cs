using System.Security.Claims;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Submissions;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Route("api/submissions")]
public sealed class SubmissionsController : ControllerBase
{
    private readonly ISubmissionService _service;
    private readonly IPolicyCreationService _policyCreationService;

    public SubmissionsController(ISubmissionService service, IPolicyCreationService policyCreationService)
    {
        _service = service;
        _policyCreationService = policyCreationService;
    }

    [HttpGet]
    public async Task<IActionResult> Search(
        [FromQuery] Guid tenantId,
        [FromQuery] string? searchTerm,
        [FromQuery] string? status,
        [FromQuery] string? lineOfBusiness,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
        => Ok(await _service.SearchAsync(tenantId, searchTerm, status, lineOfBusiness, pageNumber, pageSize, cancellationToken));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item is null ? NotFound() : Ok(item);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateSubmissionRequest request, CancellationToken cancellationToken)
    {
        var id = await _service.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id }, new { id });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateSubmissionRequest request, CancellationToken cancellationToken)
    {
        await _service.UpdateAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpPost("proposals/{proposalId:guid}/present")]
    [Authorize]
    public async Task<IActionResult> PresentProposal(Guid proposalId, [FromBody] ProposalPresentationRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "PROPOSAL_DELIVER", out var denied)) return denied;
        await _service.PresentProposalAsync(proposalId, request with { PresentedByUserId = GetUserId() }, cancellationToken);
        return NoContent();
    }

    [HttpGet("proposal-options")]
    [Authorize]
    public async Task<IActionResult> GetProposalOptions([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => CanAccess(tenantId, "PROPOSAL_VIEW", out var denied) ? Ok(await _service.GetProposalWorkflowOptionsAsync(tenantId, cancellationToken)) : denied;

    [HttpPatch("{id:guid}/assign")]
    public async Task<IActionResult> Assign(Guid id, [FromBody] AssignSubmissionRequest request, CancellationToken cancellationToken)
    {
        await _service.AssignAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpGet("{id:guid}/activities")]
    public async Task<IActionResult> GetActivities(Guid id, CancellationToken cancellationToken)
        => Ok(await _service.GetActivitiesAsync(id, cancellationToken));

    [HttpPost("{id:guid}/notes")]
    public async Task<IActionResult> AddNote(Guid id, [FromBody] AddSubmissionNoteRequest request, CancellationToken cancellationToken)
        => Ok(new { id = await _service.AddNoteAsync(id, request, cancellationToken) });

    [HttpGet("{id:guid}/documents")]
    public async Task<IActionResult> GetDocuments(Guid id, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Ok(await _service.GetDocumentsAsync(id, tenantId, cancellationToken));

    [HttpGet("{id:guid}/tasks")]
    public async Task<IActionResult> GetTasks(Guid id, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Ok(await _service.GetTasksAsync(id, tenantId, cancellationToken));

    [HttpPost("{id:guid}/tasks")]
    public async Task<IActionResult> CreateFollowUpTask(Guid id, [FromBody] CreateSubmissionFollowUpTaskRequest request, CancellationToken cancellationToken)
        => Ok(new { id = await _service.CreateFollowUpTaskAsync(id, request, cancellationToken) });

    [HttpGet("{id:guid}/lines")]
    public async Task<IActionResult> GetLines(Guid id, CancellationToken cancellationToken)
        => Ok(await _service.GetLinesAsync(id, cancellationToken));

    [HttpGet("{id:guid}/quotes/{quoteId:guid}/commission-estimate")]
    public async Task<IActionResult> GetBindCommissionEstimate(Guid id, Guid quoteId, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => TryTenant(tenantId, out var denied)
            ? Ok(await _service.GetBindCommissionEstimateAsync(id, quoteId, tenantId, cancellationToken))
            : denied;

    [HttpGet("{id:guid}/intake")]
    public async Task<IActionResult> GetIntake(Guid id, CancellationToken cancellationToken)
        => Ok(await _service.GetIntakeAsync(id, cancellationToken));

    [HttpPatch("{id:guid}/intake/{intakeQuestionId:guid}")]
    public async Task<IActionResult> UpdateIntakeQuestion(Guid id, Guid intakeQuestionId, [FromBody] UpdateSubmissionIntakeQuestionRequest request, CancellationToken cancellationToken)
    {
        await _service.UpdateIntakeQuestionAsync(id, intakeQuestionId, request, cancellationToken);
        return NoContent();
    }

    [HttpGet("{id:guid}/intake/{intakeQuestionId:guid}/evidence-documents")]
    public async Task<IActionResult> GetReadinessEvidenceDocuments(Guid id, Guid intakeQuestionId, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Ok(await _service.GetReadinessEvidenceDocumentsAsync(id, intakeQuestionId, tenantId, cancellationToken));

    [HttpPut("{id:guid}/intake/{intakeQuestionId:guid}/evidence-documents")]
    public async Task<IActionResult> ReplaceReadinessEvidenceDocuments(Guid id, Guid intakeQuestionId, [FromBody] ReplaceSubmissionReadinessEvidenceRequest request, CancellationToken cancellationToken)
    {
        await _service.ReplaceReadinessEvidenceDocumentsAsync(id, intakeQuestionId, request, cancellationToken);
        return NoContent();
    }

    [HttpGet("{id:guid}/document-checklist")]
    public async Task<IActionResult> GetDocumentChecklist(Guid id, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Ok(await _service.GetDocumentChecklistAsync(id, tenantId, cancellationToken));

    [HttpGet("{id:guid}/readiness")]
    public async Task<IActionResult> GetReadiness(Guid id, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Ok(await _service.GetReadinessAsync(id, tenantId, cancellationToken));

    [HttpGet("{id:guid}/markets/{marketId:guid}/readiness")]
    public async Task<IActionResult> GetMarketReadiness(Guid id, Guid marketId, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Ok(await _service.GetMarketReadinessAsync(id, marketId, tenantId, cancellationToken));

    [HttpGet("{id:guid}/package-preview")]
    public async Task<IActionResult> GetPackagePreview(Guid id, [FromQuery] Guid tenantId, [FromQuery] Guid? submissionMarketId, CancellationToken cancellationToken)
        => Ok(await _service.GetSubmissionPackagePreviewAsync(id, submissionMarketId, tenantId, cancellationToken));

    [HttpGet("readiness-requirements")]
    public async Task<IActionResult> GetReadinessRequirements([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken cancellationToken)
        => Ok(await _service.GetReadinessRequirementsAsync(tenantId, searchTerm, cancellationToken));

    [HttpPost("readiness-requirements")]
    public async Task<IActionResult> CreateReadinessRequirement([FromBody] UpsertSubmissionReadinessRequirementRequest request, CancellationToken cancellationToken)
        => Ok(new { id = await _service.UpsertReadinessRequirementAsync(null, request, cancellationToken) });

    [HttpPut("readiness-requirements/{requirementId:guid}")]
    public async Task<IActionResult> UpdateReadinessRequirement(Guid requirementId, [FromBody] UpsertSubmissionReadinessRequirementRequest request, CancellationToken cancellationToken)
    {
        await _service.UpsertReadinessRequirementAsync(requirementId, request, cancellationToken);
        return NoContent();
    }

    [HttpDelete("readiness-requirements/{requirementId:guid}")]
    public async Task<IActionResult> DeleteReadinessRequirement(Guid requirementId, [FromQuery] Guid tenantId, [FromQuery] Guid? modifiedByUserId, CancellationToken cancellationToken)
    {
        await _service.DeleteReadinessRequirementAsync(requirementId, tenantId, modifiedByUserId, cancellationToken);
        return NoContent();
    }

    [HttpGet("task-templates")]
    public async Task<IActionResult> GetTaskTemplates([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Ok(await _service.GetTaskTemplatesAsync(tenantId, cancellationToken));

    [HttpGet("metrics")]
    public async Task<IActionResult> GetMetrics([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Ok(await _service.GetMetricsAsync(tenantId, cancellationToken));

    [HttpGet("policy-creation-sources")]
    public async Task<IActionResult> GetPolicyCreationSources([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Ok(await _service.GetPolicyCreationSourcesAsync(tenantId, cancellationToken));

    [HttpGet("policy-bind-statuses")]
    public async Task<IActionResult> GetPolicyBindStatuses([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Ok(await _service.GetPolicyBindStatusesAsync(tenantId, cancellationToken));

    [HttpGet("bind-queue")]
    [Authorize]
    public async Task<IActionResult> GetBindQueue([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => TryTenant(tenantId, out var denied) ? Ok(await _service.GetBindQueueAsync(tenantId, cancellationToken)) : denied;

    [HttpGet("bind-requests/{bindRequestId:guid}")]
    [Authorize]
    public async Task<IActionResult> GetBindRequest(Guid bindRequestId, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        if (!TryTenant(tenantId, out var denied)) return denied;
        var detail = await _service.GetBindRequestDetailAsync(bindRequestId, tenantId, cancellationToken);
        return detail is null ? NotFound() : Ok(detail);
    }

    [HttpGet("bind-requests/{bindRequestId:guid}/binder-review")]
    [Authorize]
    public async Task<IActionResult> GetBinderReview(Guid bindRequestId, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        if (!CanAccess(tenantId, "POLICY_VIEW", out var denied)) return denied;
        var review = await _policyCreationService.GetBinderReviewAsync(bindRequestId, tenantId, cancellationToken);
        return review is null ? NotFound() : Ok(review);
    }

    [HttpPut("bind-requests/{bindRequestId:guid}/binder-review")]
    [Authorize]
    public async Task<IActionResult> SaveBinderReview(Guid bindRequestId, [FromBody] UpsertBinderReviewRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "WORKBENCH_PRODUCER", out var denied)) return denied;
        var userId = GetUserId();
        if (!userId.HasValue) return Forbid();
        request.ReviewedByUserId = userId.Value;
        return Ok(await _policyCreationService.SaveBinderReviewAsync(bindRequestId, request, cancellationToken));
    }

    [HttpPost("bind-requests/{bindRequestId:guid}/binder-review/decision")]
    [Authorize]
    public async Task<IActionResult> DecideBinderReview(Guid bindRequestId, [FromBody] DecideBinderReviewRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "WORKBENCH_PRODUCER", out var denied)) return denied;
        var userId = GetUserId();
        if (!userId.HasValue) return Forbid();
        await _policyCreationService.DecideBinderReviewAsync(bindRequestId, request with { DecidedByUserId = userId.Value }, cancellationToken);
        return NoContent();
    }

    [HttpPost("bind-requests/{bindRequestId:guid}/policy-generation")]
    [Authorize]
    public async Task<IActionResult> QueuePolicyGeneration(Guid bindRequestId, [FromBody] QueuePolicyGenerationRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "WORKBENCH_PRODUCER", out var denied)) return denied;
        var userId = GetUserId();
        if (!userId.HasValue) return Forbid();
        return Accepted(await _policyCreationService.QueuePolicyGenerationAsync(bindRequestId, request with { RequestedByUserId = userId.Value }, cancellationToken));
    }

    [HttpPost("bind-requests/{bindRequestId:guid}/validate")]
    [Authorize]
    public async Task<IActionResult> ValidateBindRequest(Guid bindRequestId, [FromBody] ValidateBindRequestRequest request, CancellationToken cancellationToken)
        => TryTenant(request.TenantId, out var denied)
            ? Ok(await _service.ValidateBindRequestAsync(bindRequestId, request with { ValidatedByUserId = GetUserId() }, cancellationToken))
            : denied;

    [HttpPatch("bind-requests/{bindRequestId:guid}/status")]
    [Authorize]
    public async Task<IActionResult> UpdateBindRequestStatus(Guid bindRequestId, [FromBody] UpdateBindRequestStatusRequest request, CancellationToken cancellationToken)
    {
        if (!TryTenant(request.TenantId, out var denied)) return denied;
        await _service.UpdateBindRequestStatusAsync(bindRequestId, request with
        {
            ChangedByUserId = GetUserId(),
            IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
            DeviceInfo = Request.Headers.UserAgent.ToString()
        }, cancellationToken);
        return NoContent();
    }

    [HttpPost("bind-requests/{bindRequestId:guid}/approvals")]
    [Authorize]
    public async Task<IActionResult> RequestBindApproval(Guid bindRequestId, [FromBody] RequestBindApprovalRequest request, CancellationToken cancellationToken)
    {
        if (!TryTenant(request.TenantId, out var denied)) return denied;
        var userId = GetUserId();
        if (!userId.HasValue || userId == Guid.Empty) return Forbid();
        var id = await _service.RequestBindApprovalAsync(bindRequestId, request with { RequestedByUserId = userId.Value }, cancellationToken);
        return Ok(new { id });
    }

    [HttpPatch("bind-requests/{bindRequestId:guid}/approvals/{approvalId:guid}")]
    [Authorize]
    public async Task<IActionResult> DecideBindApproval(Guid bindRequestId, Guid approvalId, [FromBody] DecideBindApprovalRequest request, CancellationToken cancellationToken)
    {
        if (!TryTenant(request.TenantId, out var denied)) return denied;
        var userId = GetUserId();
        if (!userId.HasValue) return Forbid();
        await _service.DecideBindApprovalAsync(bindRequestId, approvalId, request with { DecisionByUserId = userId.Value }, cancellationToken);
        return NoContent();
    }

    [HttpPost("bind-requests/{bindRequestId:guid}/carrier-responses")]
    [Authorize]
    public async Task<IActionResult> RecordBindCarrierResponse(Guid bindRequestId, [FromBody] RecordBindCarrierResponseRequest request, CancellationToken cancellationToken)
    {
        if (!TryTenant(request.TenantId, out var denied)) return denied;
        var policyId = await _service.RecordBindCarrierResponseAsync(bindRequestId, request with { RecordedByUserId = GetUserId() }, cancellationToken);
        return Ok(new { policyId });
    }

    [HttpPost("bind-requests/{bindRequestId:guid}/packages")]
    [Authorize]
    public async Task<IActionResult> PrepareBindPackage(Guid bindRequestId, [FromBody] PrepareBindPackageRequest request, CancellationToken cancellationToken)
    {
        if (!TryTenant(request.TenantId, out var denied)) return denied;
        return Ok(await _service.PrepareBindPackageAsync(bindRequestId, request with { PreparedByUserId = GetUserId() }, cancellationToken));
    }

    [HttpGet("{id:guid}/policy-bind-transactions")]
    public async Task<IActionResult> GetPolicyBindTransactions(Guid id, CancellationToken cancellationToken)
        => Ok(await _service.GetPolicyBindTransactionsAsync(id, cancellationToken));

    [HttpPost("{id:guid}/submit-to-market")]
    public async Task<IActionResult> SubmitToMarket(Guid id, [FromBody] SubmitSubmissionToMarketRequest request, CancellationToken cancellationToken)
        => Ok(await _service.SubmitToMarketAsync(id, request, cancellationToken));

    [HttpPost("{id:guid}/request-quote")]
    public async Task<IActionResult> RequestQuote(Guid id, [FromBody] RequestSubmissionQuoteRequest request, CancellationToken cancellationToken)
        => Ok(await _service.RequestQuoteAsync(id, request, cancellationToken));

    [HttpPost("{id:guid}/copy")]
    public async Task<IActionResult> Copy(Guid id, [FromBody] CopySubmissionRequest request, CancellationToken cancellationToken)
        => Ok(await _service.CopyAsync(id, request, cancellationToken));

    [HttpPost("{id:guid}/decline")]
    public async Task<IActionResult> Decline(Guid id, [FromBody] DeclineSubmissionRequest request, CancellationToken cancellationToken)
        => Ok(await _service.DeclineAsync(id, request, cancellationToken));

    [HttpPost("{id:guid}/create-policy")]
    public async Task<IActionResult> CreatePolicy(Guid id, [FromBody] CreatePolicyFromSubmissionRequest request, CancellationToken cancellationToken)
        => Ok(await _service.CreatePolicyAsync(id, request, cancellationToken));

    // ── Markets ───────────────────────────────────────────────────────

    [HttpGet("{id:guid}/markets")]
    public async Task<IActionResult> GetMarkets(Guid id, CancellationToken cancellationToken)
        => Ok(await _service.GetMarketsAsync(id, cancellationToken));

    [HttpGet("{id:guid}/markets/suggestions")]
    public async Task<IActionResult> GetMarketSuggestions(Guid id, CancellationToken cancellationToken)
        => Ok(await _service.GetMarketSuggestionsAsync(id, cancellationToken));

    [HttpPost("markets/synchronize-overdue")]
    public async Task<IActionResult> SynchronizeOverdueMarkets(CancellationToken cancellationToken)
        => Ok(new { updated = await _service.SynchronizeOverdueMarketRequestsAsync(cancellationToken) });

    [HttpPost("{id:guid}/markets")]
    public async Task<IActionResult> AddMarket(Guid id, [FromBody] AddSubmissionMarketRequest request, CancellationToken cancellationToken)
    {
        var marketId = await _service.AddMarketAsync(request with { SubmissionId = id }, cancellationToken);
        return Ok(new { id = marketId });
    }

    [HttpPatch("markets/{marketId:guid}/status")]
    public async Task<IActionResult> UpdateMarketStatus(Guid marketId, [FromBody] UpdateSubmissionMarketStatusRequest request, CancellationToken cancellationToken)
    {
        await _service.UpdateMarketStatusAsync(marketId, request, cancellationToken);
        return NoContent();
    }

    [HttpPatch("markets/{marketId:guid}/package")]
    public async Task<IActionResult> UpdateMarketPackage(Guid marketId, [FromBody] UpdateSubmissionMarketPackageRequest request, CancellationToken cancellationToken)
    {
        await _service.UpdateMarketPackageAsync(request with { SubmissionMarketId = marketId }, cancellationToken);
        return NoContent();
    }

    [HttpDelete("markets/{marketId:guid}")]
    public async Task<IActionResult> RemoveMarket(Guid marketId, CancellationToken cancellationToken)
    {
        await _service.RemoveMarketAsync(marketId, cancellationToken);
        return NoContent();
    }

    // ── Bound Policy ──────────────────────────────────────────────────

    [HttpGet("policies")]
    public async Task<IActionResult> SearchPolicies(
        [FromQuery] Guid tenantId,
        [FromQuery] string? searchTerm,
        [FromQuery] string? status,
        [FromQuery] string? lineOfBusiness,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
        => Ok(await _service.SearchPoliciesAsync(tenantId, searchTerm, status, lineOfBusiness, pageNumber, pageSize, cancellationToken));

    [HttpGet("policies/{policyId:guid}")]
    [Authorize]
    public async Task<IActionResult> GetPolicyById(Guid policyId, CancellationToken cancellationToken)
    {
        var claim = User.FindFirstValue("tenant_id") ?? User.FindFirstValue("tenantId") ?? User.FindFirstValue("TenantId");
        if (!Guid.TryParse(claim, out var tenantId) || !TryTenant(tenantId, out _)) return Forbid();
        var policy = await _service.GetPolicyByIdAsync(tenantId, policyId, cancellationToken);
        return policy is null ? NotFound() : Ok(policy);
    }

    [HttpPost("policies")]
    public async Task<IActionResult> CreatePolicyRegister([FromBody] UpsertPolicyRegisterRequest request, CancellationToken cancellationToken)
    {
        var id = await _service.CreatePolicyRegisterAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetPolicyById), new { policyId = id }, new { id });
    }

    [HttpPut("policies/{policyId:guid}")]
    public async Task<IActionResult> UpdatePolicyRegister(Guid policyId, [FromBody] UpsertPolicyRegisterRequest request, CancellationToken cancellationToken)
    {
        await _service.UpdatePolicyRegisterAsync(policyId, request, cancellationToken);
        return NoContent();
    }

    [HttpPost("policies/{policyId:guid}/actions")]
    public async Task<IActionResult> ExecutePolicyRegisterAction(Guid policyId, [FromBody] PolicyRegisterActionRequest request, CancellationToken cancellationToken)
        => Ok(await _service.ExecutePolicyRegisterActionAsync(policyId, request, cancellationToken));

    [HttpGet("quotes/register")]
    [Authorize]
    public async Task<IActionResult> GetQuoteRegister([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => TryTenant(tenantId, out var denied) ? Ok(await _service.GetQuoteRegisterAsync(tenantId, cancellationToken)) : denied;

    [HttpGet("{id:guid}/quotes")]
    [Authorize]
    public async Task<IActionResult> GetQuotes(Guid id, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => TryTenant(tenantId, out var denied) ? Ok(await _service.GetQuoteComparisonAsync(id, tenantId, cancellationToken)) : denied;

    [HttpPost("{id:guid}/quotes/response")]
    public async Task<IActionResult> RecordQuoteResponse(Guid id, [FromBody] RecordSubmissionQuoteResponseRequest request, CancellationToken cancellationToken)
        => Ok(await _service.RecordQuoteResponseAsync(id, request, cancellationToken));

    [HttpPost("{id:guid}/carrier-inbound-responses")]
    public async Task<IActionResult> RecordCarrierInboundResponse(Guid id, [FromBody] RecordCarrierInboundResponseRequest request, CancellationToken cancellationToken)
        => Ok(new { id = await _service.RecordCarrierInboundResponseAsync(id, request, cancellationToken) });

    [HttpPatch("{id:guid}/quotes/{quoteId:guid}")]
    public async Task<IActionResult> UpdateQuote(Guid id, Guid quoteId, [FromBody] UpdateSubmissionQuoteRequest request, CancellationToken cancellationToken)
    {
        if (!TryTenant(request.TenantId, out var denied)) return denied;
        var quote = await _service.GetQuoteByIdAsync(quoteId, request.TenantId, cancellationToken);
        if (quote is null || quote.SubmissionId != id) return NotFound();
        await _service.UpdateQuoteAsync(quoteId, request with { ModifiedByUserId = GetUserId(), ReceivedByUserId = GetUserId() }, cancellationToken);
        return NoContent();
    }

    [HttpPost("{id:guid}/quotes/select")]
    public async Task<IActionResult> SelectQuote(Guid id, [FromBody] SelectSubmissionQuoteRequest request, CancellationToken cancellationToken)
    {
        if (!TryTenant(request.TenantId, out var denied)) return denied;
        await _service.SelectQuoteAsync(id, request with { SelectedByUserId = GetUserId() }, cancellationToken);
        return NoContent();
    }

    [HttpGet("{id:guid}/proposals")]
    [Authorize]
    public async Task<IActionResult> GetProposals(Guid id, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => CanAccess(tenantId, "PROPOSAL_VIEW", out var denied) ? Ok(await _service.GetProposalsAsync(id, tenantId, cancellationToken)) : denied;

    [HttpGet("proposals/{proposalId:guid}")]
    [Authorize]
    public async Task<IActionResult> GetProposalById(Guid proposalId, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        if (!CanAccess(tenantId, "PROPOSAL_VIEW", out var denied)) return denied;
        var proposal = await _service.GetProposalByIdAsync(proposalId, tenantId, cancellationToken);
        return proposal is null ? NotFound() : Ok(proposal);
    }

    [HttpGet("opportunities/{opportunityId:guid}/proposal-launch")]
    [Authorize]
    public async Task<IActionResult> GetProposalWorkflowLaunch(Guid opportunityId, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => CanAccess(tenantId, "PROPOSAL_VIEW", out var denied) ? Ok(await _service.GetProposalWorkflowLaunchAsync(opportunityId, tenantId, cancellationToken)) : denied;

    [HttpPost("{id:guid}/proposals")]
    [Authorize]
    public async Task<IActionResult> GenerateProposal(Guid id, [FromBody] GenerateProposalRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "PROPOSAL_CREATE", out var denied)) return denied;
        return Ok(new { id = await _service.GenerateProposalAsync(request with { SubmissionId = id, GeneratedByUserId = GetUserId() }, cancellationToken) });
    }

    [HttpPost("proposals/{proposalId:guid}/deliver")]
    [Authorize]
    public async Task<IActionResult> DeliverProposal(Guid proposalId, [FromBody] ProposalDeliveryRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "PROPOSAL_DELIVER", out var denied)) return denied;
        return Ok(await _service.DeliverProposalAsync(proposalId, request with { SentByUserId = GetUserId() }, cancellationToken));
    }

    [HttpGet("proposals/{proposalId:guid}/deliveries")]
    [Authorize]
    public async Task<IActionResult> GetProposalDeliveries(Guid proposalId, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => CanAccess(tenantId, "PROPOSAL_VIEW", out var denied) ? Ok(await _service.GetProposalDeliveriesAsync(proposalId, tenantId, cancellationToken)) : denied;

    [HttpGet("proposal-deliveries/monitor")]
    [Authorize]
    public async Task<IActionResult> GetProposalDeliveryMonitor([FromQuery] Guid tenantId, [FromQuery] string? status, [FromQuery] string? searchTerm, CancellationToken cancellationToken)
        => CanAccess(tenantId, "PROPOSAL_VIEW", out var denied) ? Ok(await _service.GetProposalDeliveryMonitorAsync(tenantId, status, searchTerm, cancellationToken)) : denied;

    [HttpPost("proposal-deliveries/{dispatchId:guid}/retry")]
    [Authorize]
    public async Task<IActionResult> RetryProposalDelivery(Guid dispatchId, [FromBody] RetryProposalDeliveryRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "PROPOSAL_DELIVER", out var denied)) return denied;
        return Ok(await _service.RetryProposalDeliveryAsync(dispatchId, request with { RequestedByUserId = GetUserId() }, cancellationToken));
    }

    [HttpPatch("proposal-deliveries/{dispatchId:guid}/recipient")]
    [Authorize]
    public async Task<IActionResult> UpdateProposalDeliveryRecipient(Guid dispatchId, [FromBody] UpdateProposalDeliveryRecipientRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "PROPOSAL_DELIVER", out var denied)) return denied;
        return Ok(await _service.UpdateProposalDeliveryRecipientAsync(dispatchId, request with { ModifiedByUserId = GetUserId() }, cancellationToken));
    }

    [HttpPost("proposal-deliveries/{dispatchId:guid}/resend")]
    [Authorize]
    public async Task<IActionResult> ResendProposalDelivery(Guid dispatchId, [FromBody] ResendProposalDeliveryRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "PROPOSAL_DELIVER", out var denied)) return denied;
        return Ok(await _service.ResendProposalDeliveryAsync(dispatchId, request with { RequestedByUserId = GetUserId() }, cancellationToken));
    }

    [HttpDelete("proposal-deliveries/{dispatchId:guid}")]
    [Authorize]
    public async Task<IActionResult> DeleteProposalDelivery(Guid dispatchId, [FromQuery] Guid tenantId, [FromQuery] string reason, CancellationToken cancellationToken)
    {
        if (!CanAccess(tenantId, "PROPOSAL_DELIVER", out var denied)) return denied;
        await _service.DeleteProposalDeliveryAsync(dispatchId, new DeleteProposalDeliveryRequest(tenantId, reason, GetUserId()), cancellationToken);
        return NoContent();
    }

    [HttpGet("proposal-delivery-providers")]
    [Authorize]
    public async Task<IActionResult> GetProposalDeliveryProviders([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => CanAccess(tenantId, "PROPOSAL_VIEW", out var denied) ? Ok(await _service.GetProposalDeliveryProvidersAsync(tenantId, cancellationToken)) : denied;

    [HttpPut("proposal-delivery-providers/{providerId:guid}")]
    [Authorize]
    public async Task<IActionResult> UpdateProposalDeliveryProvider(Guid providerId, [FromBody] UpdateProposalDeliveryProviderRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "PROPOSAL_WEBHOOK_MANAGE", out var denied)) return denied;
        try
        {
            await _service.UpdateProposalDeliveryProviderAsync(providerId, request with { ModifiedByUserId = GetUserId() }, cancellationToken);
            return NoContent();
        }
        catch (SqlException ex) when (ex.Number is 52046 or 52047 or 52048)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("proposals/{proposalId:guid}/review")]
    [Authorize]
    public async Task<IActionResult> SubmitProposalReview(Guid proposalId, [FromBody] SubmitProposalReviewRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "PROPOSAL_CREATE", out var denied)) return denied;
        await _service.SubmitProposalReviewAsync(proposalId, request with { RequestedByUserId = GetUserId() }, cancellationToken);
        return NoContent();
    }

    [HttpPost("proposals/{proposalId:guid}/review-decision")]
    [Authorize]
    public async Task<IActionResult> DecideProposalReview(Guid proposalId, [FromBody] DecideProposalReviewRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, request.DecisionCode == "Approved" ? "PROPOSAL_APPROVE" : "PROPOSAL_REVIEW", out var denied)) return denied;
        await _service.DecideProposalReviewAsync(proposalId, request with { DecidedByUserId = GetUserId() }, cancellationToken);
        return NoContent();
    }

    [HttpPost("proposals/{proposalId:guid}/recipients")]
    [Authorize]
    public async Task<IActionResult> UpsertProposalRecipient(Guid proposalId, [FromBody] UpsertProposalRecipientRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "PROPOSAL_CREATE", out var denied)) return denied;
        var id = await _service.UpsertProposalRecipientAsync(proposalId, request with { ModifiedByUserId = GetUserId() }, cancellationToken);
        return Ok(new { id });
    }

    [HttpDelete("proposals/{proposalId:guid}/recipients/{recipientId:guid}")]
    [Authorize]
    public async Task<IActionResult> DeleteProposalRecipient(Guid proposalId, Guid recipientId, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        if (!CanAccess(tenantId, "PROPOSAL_CREATE", out var denied)) return denied;
        await _service.DeleteProposalRecipientAsync(proposalId, recipientId, tenantId, GetUserId(), cancellationToken);
        return NoContent();
    }

    [HttpGet("proposal-sla-policies")]
    [Authorize]
    public async Task<IActionResult> GetProposalSlaPolicies([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => CanAccess(tenantId, "PROPOSAL_VIEW", out var denied) ? Ok(await _service.GetProposalSlaPoliciesAsync(tenantId, cancellationToken)) : denied;

    [HttpPut("proposal-sla-policies")]
    [Authorize]
    public async Task<IActionResult> UpsertProposalSlaPolicy([FromBody] UpsertProposalSlaPolicyRequest request, CancellationToken cancellationToken)
    {
        if (!CanAccess(request.TenantId, "PROPOSAL_SLA_MANAGE", out var denied)) return denied;
        var id = await _service.UpsertProposalSlaPolicyAsync(request with { ModifiedByUserId = GetUserId() }, cancellationToken);
        return Ok(new { id });
    }

    [HttpGet("proposals/{proposalId:guid}/bind-continuation")]
    [Authorize]
    public async Task<IActionResult> GetProposalBindContinuation(Guid proposalId, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => CanAccess(tenantId, "PROPOSAL_VIEW", out var denied) ? Ok(await _service.GetProposalBindContinuationAsync(proposalId, tenantId, cancellationToken)) : denied;

    [HttpGet("{id:guid}/policy")]
    public async Task<IActionResult> GetPolicy(Guid id, CancellationToken cancellationToken)
    {
        var policy = await _service.GetPolicyBySubmissionAsync(id, cancellationToken);
        return policy is null ? NotFound() : Ok(policy);
    }

    private bool TryTenant(Guid requestedTenantId, out IActionResult denied)
    {
        denied = Forbid();
        var claim = User.FindFirstValue("tenant_id") ?? User.FindFirstValue("tenantId") ?? User.FindFirstValue("TenantId");
        return requestedTenantId != Guid.Empty && Guid.TryParse(claim, out var authenticatedTenantId) && authenticatedTenantId == requestedTenantId;
    }

    private bool CanAccess(Guid tenantId, string permission, out IActionResult denied)
    {
        if (!TryTenant(tenantId, out denied)) return false;
        return User.HasClaim("permission", permission)
            || User.HasClaim("permission", "NAV_ALL")
            || User.IsInRole("SYSTEM_ADMIN")
            || User.IsInRole("TENANT_ADMIN");
    }

    private Guid? GetUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(claim, out var userId) ? userId : null;
    }
}

[ApiController]
[Authorize]
[Route("api/submissions/reference-options")]
public sealed class SubmissionReferenceOptionsController : ControllerBase
{
    private readonly ISubmissionReferenceOptionService _service;
    public SubmissionReferenceOptionsController(ISubmissionReferenceOptionService service) => _service = service;

    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] Guid tenantId,
        [FromQuery] string? optionGroup = null,
        CancellationToken cancellationToken = default)
    {
        var claim = User.FindFirstValue("tenant_id") ?? User.FindFirstValue("tenantId") ?? User.FindFirstValue("TenantId");
        return tenantId != Guid.Empty && Guid.TryParse(claim, out var authenticatedTenantId) && authenticatedTenantId == tenantId
            ? Ok(await _service.GetAllAsync(tenantId, optionGroup, cancellationToken))
            : Forbid();
    }
}
