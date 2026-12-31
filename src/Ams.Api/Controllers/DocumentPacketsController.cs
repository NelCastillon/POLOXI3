using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Documents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/document-packets")]
public sealed class DocumentPacketsController : ControllerBase
{
    private readonly IDocumentPacketService _service;

    public DocumentPacketsController(IDocumentPacketService service) => _service = service;

    [HttpGet]
    public async Task<IActionResult> GetByTenant([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => GetTenant("DMS.DOCUMENTS.READ", "DOCUMENT_VIEW") is Guid authorizedTenant && authorizedTenant == tenantId
            ? Ok(await _service.GetByTenantAsync(tenantId, cancellationToken)) : Forbid();

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (GetTenant("DMS.DOCUMENTS.READ", "DOCUMENT_VIEW") is not Guid tenantId) return Forbid();
        var packet = await _service.GetByIdAsync(tenantId, id, cancellationToken);
        return packet is null ? NotFound() : Ok(packet);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateDocumentPacketRequest request, CancellationToken cancellationToken)
    {
        if (GetTenant("DMS.DOCUMENTS.UPLOAD") is not Guid tenantId || tenantId != request.TenantId) return Forbid();
        var id = await _service.CreateAsync(request with { PacketName = request.PacketName.Trim(), PacketType = request.PacketType.Trim(), AiAssisted = false, CreatedByUserId = AuthenticatedRequestContext.GetUserId(User) }, cancellationToken);
        return id == Guid.Empty ? BadRequest(new ProblemDetails { Detail = "Select an active packet template for this tenant." }) : Ok(id);
    }

    [HttpPost("{id:guid}/documents")]
    public async Task<IActionResult> AddDocument(Guid id, [FromBody] AddDocumentPacketDocumentRequest request, CancellationToken cancellationToken)
    {
        if (GetTenant("DMS.DOCUMENTS.UPDATE") is not Guid tenantId || GetTenant("DMS.DOCUMENTS.READ", "DOCUMENT_VIEW") != tenantId) return Forbid();
        if (id != request.DocumentPacketId || request.DocumentId is null || request.DocumentId == Guid.Empty)
            return BadRequest(new ProblemDetails { Detail = "Select a source document and use the matching packet ID." });
        var memberId = await _service.AddDocumentAsync(tenantId, request with { CreatedByUserId = AuthenticatedRequestContext.GetUserId(User) }, cancellationToken);
        return memberId.HasValue ? Ok(memberId.Value) : Conflict(new ProblemDetails { Detail = "The draft packet or document is unavailable, the file name is too long, or the document is already attached." });
    }

    [HttpDelete("documents/{packetDocumentId:guid}")]
    public async Task<IActionResult> RemoveDocument(Guid packetDocumentId, [FromQuery] Guid? modifiedByUserId, CancellationToken cancellationToken)
    {
        if (GetTenant("DMS.DOCUMENTS.UPDATE") is not Guid tenantId) return Forbid();
        return await _service.RemoveDocumentAsync(tenantId, packetDocumentId, AuthenticatedRequestContext.GetUserId(User), cancellationToken) ? NoContent() : NotFound();
    }

    [HttpPut("{id:guid}/documents/reorder")]
    public async Task<IActionResult> ReorderDocuments(Guid id, [FromBody] ReorderDocumentPacketDocumentsRequest request, CancellationToken cancellationToken)
    {
        if (GetTenant("DMS.DOCUMENTS.UPDATE") is not Guid tenantId) return Forbid();
        if (id != request.DocumentPacketId || request.PacketDocumentIds is not { Count: > 0 } ids
            || ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Count)
            return BadRequest(new ProblemDetails { Detail = "Supply the matching packet ID and a complete list of unique member IDs." });
        return await _service.ReorderDocumentsAsync(tenantId, request with { ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User) }, cancellationToken)
            ? NoContent() : Conflict(new ProblemDetails { Detail = "The packet is no longer editable or its membership changed. Refresh and retry." });
    }

    [HttpPost("{id:guid}/send")]
    public IActionResult Send(Guid id)
    {
        if (GetTenant("DMS.DOCUMENTS.UPDATE") is null) return Forbid();
        return StatusCode(501, new ProblemDetails { Detail = "Packet delivery is not implemented." });
    }

    [HttpPatch("{id:guid}/status")]
    public IActionResult UpdateStatus(Guid id)
    {
        if (GetTenant("DMS.DOCUMENTS.UPDATE") is null) return Forbid();
        return StatusCode(501, new ProblemDetails { Detail = "Packet processing is not implemented." });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, [FromQuery] Guid? modifiedByUserId, CancellationToken cancellationToken)
    {
        if (GetTenant("DMS.DOCUMENTS.DELETE", allowManage: false) is not Guid tenantId) return Forbid();
        return await _service.DeleteAsync(tenantId, id, AuthenticatedRequestContext.GetUserId(User), cancellationToken) ? NoContent() : NotFound();
    }

    private Guid? GetTenant(params string[] permissions) => GetTenant(permissions, allowManage: true);

    private Guid? GetTenant(string permission, bool allowManage) => GetTenant([permission], allowManage);

    private Guid? GetTenant(string[] permissions, bool allowManage)
        => AuthenticatedRequestContext.GetTenantId(User) is Guid tenantId && tenantId != Guid.Empty
            && (User.IsInRole("SYSTEM_ADMIN") || User.IsInRole("TENANT_ADMIN") || (allowManage && User.HasClaim("permission", "DMS.DOCUMENTS.MANAGE"))
                || permissions.Any(permission => User.HasClaim("permission", permission))) ? tenantId : null;
}
