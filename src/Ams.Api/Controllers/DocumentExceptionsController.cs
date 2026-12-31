using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Documents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/document-exceptions")]
public sealed class DocumentExceptionsController : ControllerBase
{
    private readonly IDocumentExceptionService _service;

    public DocumentExceptionsController(IDocumentExceptionService service) => _service = service;

    [HttpGet]
    public async Task<IActionResult> GetByTenant([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => GetTenant("DMS.DOCUMENTS.READ", "DOCUMENT_VIEW") is Guid authorizedTenant && authorizedTenant == tenantId
            ? Ok(await _service.GetByTenantAsync(tenantId, cancellationToken)) : Forbid();

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (GetTenant("DMS.DOCUMENTS.READ", "DOCUMENT_VIEW") is not Guid tenantId) return Forbid();
        var item = await _service.GetByIdAsync(tenantId, id, cancellationToken);
        return item is null ? NotFound() : Ok(item);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateDocumentExceptionRequest request, CancellationToken cancellationToken)
    {
        if (GetTenant("DMS.DOCUMENTS.UPLOAD") is not Guid tenantId || tenantId != request.TenantId) return Forbid();
        var id = await _service.CreateAsync(request with { Status = "Needs Review", CreatedByUserId = AuthenticatedRequestContext.GetUserId(User) }, cancellationToken);
        return id == Guid.Empty ? NotFound() : Ok(id);
    }

    [HttpPost("{id:guid}/classify")]
    public async Task<IActionResult> Classify(Guid id, [FromBody] ClassifyDocumentExceptionRequest request, CancellationToken cancellationToken)
    {
        if (GetTenant("DMS.DOCUMENTS.UPDATE") is not Guid tenantId) return Forbid();
        if (id != request.DocumentExceptionId)
        {
            return BadRequest("Route id must match request document exception id.");
        }

        return await _service.ClassifyAsync(tenantId, request with { ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User) }, cancellationToken)
            ? NoContent() : NotFound();
    }

    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] UpdateDocumentExceptionStatusRequest request, CancellationToken cancellationToken)
    {
        if (GetTenant("DMS.DOCUMENTS.UPDATE") is not Guid tenantId) return Forbid();
        if (id != request.DocumentExceptionId)
        {
            return BadRequest("Route id must match request document exception id.");
        }

        if (request.Status is not ("Needs Review" or "Dismissed"))
            return BadRequest(new ProblemDetails { Detail = "This endpoint only supports returning an exception to review or dismissing it." });
        return await _service.UpdateStatusAsync(tenantId, request with { ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User) }, cancellationToken)
            ? NoContent() : NotFound();
    }

    private Guid? GetTenant(params string[] permissions)
        => AuthenticatedRequestContext.GetTenantId(User) is Guid tenantId && tenantId != Guid.Empty
            && (User.IsInRole("SYSTEM_ADMIN") || User.IsInRole("TENANT_ADMIN") || User.HasClaim("permission", "DMS.DOCUMENTS.MANAGE")
                || permissions.Any(permission => User.HasClaim("permission", permission))) ? tenantId : null;
}
