using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text;
using Legal.Api.Security;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Abstractions.Services;
using Legal.Application.Features.Intelligence.Decision;
using Legal.Application.Features.Saas;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Legal.Api.Controllers;

[ApiController]
[Route("api/legal_decision/matters/{matterId:guid}/evidence-workspace")]
[Authorize(Policy = IntelligencePolicies.Search)]
public sealed class EvidenceWorkspaceController(IEvidenceWorkspaceRepository repository, ILegalDocumentCorpusRepository corpus, IIntelligenceExecutionService executionService, EvidenceAnalysisService analysis) : ControllerBase
{
    private Guid TenantId => AuthenticatedRequestContext.GetTenantId(User) ?? throw new UnauthorizedAccessException("Tenant context is required.");
    private Guid ActorUserId => AuthenticatedRequestContext.GetUserId(User) ?? throw new UnauthorizedAccessException("User context is required.");
    internal static bool CanReadRestricted(ClaimsPrincipal user)
        => user.HasClaim("permission", IntelligencePolicies.Configure) || user.IsInRole("SYSTEM_ADMIN") || user.IsInRole("TENANT_ADMIN");

    [HttpGet]
    public Task<IActionResult> Get(Guid matterId, CancellationToken token)
        => ExecuteAsync(matterId, async () => Ok(await repository.GetAsync(TenantId, ActorUserId, matterId, CanReadRestricted(User), token)), token);

    [HttpPost("search")]
    public Task<IActionResult> Search(Guid matterId, EvidenceSearchRequest request, CancellationToken token)
        => ExecuteAsync(matterId, async () => Ok(await repository.SearchAsync(TenantId, ActorUserId, matterId, request, CanReadRestricted(User), token)), token);

    [HttpPost("analysis")]
    public Task<IActionResult> Analyze(Guid matterId, EvidenceAnalysisRequest request, CancellationToken token)
        => ExecuteAsync(matterId, async () => Ok(await analysis.AnalyzeAsync(TenantId, ActorUserId, matterId, request, CanReadRestricted(User), token)), token);

    [HttpGet("versions/{versionId:guid}/passages")]
    public Task<IActionResult> Passages(Guid matterId, Guid versionId, CancellationToken token)
        => ExecuteAsync(matterId, async () =>
        {
            var lookup = await corpus.GetDocumentVersionContentAsync(TenantId, versionId, token);
            if (lookup?.MatterId != matterId || !await repository.CanReadVersionAsync(TenantId, ActorUserId, versionId, CanReadRestricted(User), token)) return Forbid();
            return Ok(await corpus.GetDocumentPassagesAsync(TenantId, versionId, token));
        }, token);

    [HttpPut("documents/{documentId:guid}/review")]
    [Authorize(Policy = IntelligencePolicies.Review)]
    public Task<IActionResult> SaveDocument(Guid matterId, Guid documentId, EvidenceDocumentReviewRequest request, CancellationToken token)
        => ExecuteAsync(matterId, async () => { await repository.SaveDocumentAsync(TenantId, ActorUserId, matterId, documentId, request, CanReadRestricted(User), token); return NoContent(); }, token);

    [HttpPost("passage-reviews")]
    [Authorize(Policy = IntelligencePolicies.Review)]
    public Task<IActionResult> SavePassage(Guid matterId, EvidencePassageReviewRequest request, CancellationToken token)
        => ExecuteAsync(matterId, async () => Ok(await repository.SavePassageAsync(TenantId, ActorUserId, matterId, request, CanReadRestricted(User), token)), token);

    [HttpPost("chronology")]
    [Authorize(Policy = IntelligencePolicies.Review)]
    public Task<IActionResult> SaveEvent(Guid matterId, EvidenceChronologyRequest request, CancellationToken token)
        => ExecuteAsync(matterId, async () => Ok(await repository.SaveEventAsync(TenantId, ActorUserId, matterId, request, CanReadRestricted(User), token)), token);

    [HttpPost("tasks")]
    [Authorize(Policy = IntelligencePolicies.Review)]
    public Task<IActionResult> SaveTask(Guid matterId, EvidenceTaskRequest request, CancellationToken token)
        => ExecuteAsync(matterId, async () => Ok(await repository.SaveTaskAsync(TenantId, ActorUserId, matterId, request, CanReadRestricted(User), token)), token);

    [HttpPost("saved-views")]
    public Task<IActionResult> SaveView(Guid matterId, EvidenceSavedViewRequest request, CancellationToken token)
        => ExecuteAsync(matterId, async () => Ok(await repository.SaveViewAsync(TenantId, ActorUserId, matterId, request, token)), token);

    [HttpPost("packets")]
    [Authorize(Policy = IntelligencePolicies.Review)]
    public Task<IActionResult> CreatePacket(Guid matterId, EvidencePacketRequest request, CancellationToken token)
        => ExecuteAsync(matterId, async () => Ok(await repository.CreatePacketAsync(TenantId, ActorUserId, matterId, request, token)), token);

    [HttpPost("packets/{packetId:guid}/items")]
    [Authorize(Policy = IntelligencePolicies.Review)]
    public Task<IActionResult> AddItem(Guid matterId, Guid packetId, EvidencePacketItemRequest request, CancellationToken token)
        => ExecuteAsync(matterId, async () => Ok(await repository.AddPacketItemAsync(TenantId, ActorUserId, matterId, packetId, request, CanReadRestricted(User), token)), token);

    [HttpDelete("packets/{packetId:guid}/items/{itemId:guid}")]
    [Authorize(Policy = IntelligencePolicies.Review)]
    public Task<IActionResult> RemoveItem(Guid matterId, Guid packetId, Guid itemId, CancellationToken token)
        => ExecuteAsync(matterId, async () => { await repository.RemovePacketItemAsync(TenantId, ActorUserId, matterId, packetId, itemId, token); return NoContent(); }, token);

    [HttpGet("packets/{packetId:guid}/preview")]
    public Task<IActionResult> Preview(Guid matterId, Guid packetId, CancellationToken token)
        => ExecuteAsync(matterId, async () => Content(await repository.PreviewPacketAsync(TenantId, ActorUserId, matterId, packetId, CanReadRestricted(User), token), "text/html; charset=utf-8"), token);

    [HttpGet("packets/{packetId:guid}/export")]
    public Task<IActionResult> Export(Guid matterId, Guid packetId, CancellationToken token)
        => ExecuteAsync(matterId, async () => File(Encoding.UTF8.GetBytes(await repository.ExportPacketAsync(TenantId, ActorUserId, matterId, packetId, CanReadRestricted(User), token)), "text/html", $"evidence-packet-{packetId}.html"), token);

    private async Task<IActionResult> ExecuteAsync(Guid matterId, Func<Task<IActionResult>> action, CancellationToken token)
    {
        Response.Headers.CacheControl = "no-store";
        var (denied, _) = await CapabilityGate.EnforceAsync(executionService, User, JudzCapabilities.LegalDecision, matterId, null, token);
        if (denied is not null) return denied;
        try { return await action(); }
        catch (ValidationException ex) { return Problem(statusCode: 400, title: "Evidence validation failed", detail: ex.Message); }
        catch (UnauthorizedAccessException ex) { return Problem(statusCode: 403, title: "Evidence access denied", detail: ex.Message); }
        catch (InvalidOperationException ex) { return Problem(statusCode: 409, title: "Evidence review could not be completed", detail: ex.Message); }
    }
}
