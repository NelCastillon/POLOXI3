using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.DocumentConfig;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/document-config")]
public sealed class DocumentConfigController : ControllerBase
{
    private readonly IDocumentConfigService _service;
    public DocumentConfigController(IDocumentConfigService service) => _service = service;

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        if (GetTenant() is not Guid tenantId) return Forbid();
        return await _service.GetByIdAsync(tenantId, id, ct) is { } item ? Ok(item) : NotFound();
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? kind, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        if (GetTenant() != tenantId) return Forbid();
        if (!ValidPage(pageNumber, pageSize)) return BadRequest("Invalid page number or page size (1–1000).");
        return Ok(await _service.SearchAsync(tenantId, kind, searchTerm, pageNumber, pageSize, ct));
    }

    [HttpGet("groups")]
    public async Task<IActionResult> SearchGroups([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        if (GetTenant() != tenantId) return Forbid();
        if (!ValidPage(pageNumber, pageSize)) return BadRequest("Invalid page number or page size (1–1000).");
        return Ok(await _service.SearchGroupsAsync(tenantId, searchTerm, pageNumber, pageSize, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateDocumentConfigItemRequest request, CancellationToken ct)
    {
        if (GetTenant(write: true) != request.TenantId) return Forbid();
        if (string.Equals(request.Kind, "DocumentCategory", StringComparison.OrdinalIgnoreCase) && request.Code.Length > 80)
            return BadRequest(new ProblemDetails { Detail = "Document category codes cannot exceed 80 characters." });
        var id = await _service.CreateAsync(request, ct);
        return CreatedAtAction(nameof(GetById), new { id }, new { id });
    }

    [HttpPost("groups")]
    public async Task<IActionResult> CreateGroup([FromBody] CreateDocumentGroupRequest request, CancellationToken ct)
    {
        if (GetTenant(write: true) != request.TenantId) return Forbid();
        var id = await _service.CreateGroupAsync(request, ct);
        return CreatedAtAction(nameof(GetById), new { id }, new { id });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateDocumentConfigItemRequest request, CancellationToken ct)
    {
        if (GetTenant(write: true) is not Guid tenantId) return Forbid();
        if (request.Code.Length > 80 && (await _service.GetByIdAsync(tenantId, id, ct))?.Kind == "DocumentCategory")
            return BadRequest(new ProblemDetails { Detail = "Document category codes cannot exceed 80 characters." });
        return await _service.UpdateAsync(tenantId, id, request, ct) ? NoContent() : NotFound();
    }

    [HttpPut("groups/{id:guid}")]
    public async Task<IActionResult> UpdateGroup(Guid id, [FromBody] UpdateDocumentGroupRequest request, CancellationToken ct)
    {
        if (GetTenant(write: true) is not Guid tenantId) return Forbid();
        return await _service.UpdateGroupAsync(tenantId, id, request, ct) ? NoContent() : NotFound();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (GetTenant(write: true) is not Guid tenantId) return Forbid();
        return await _service.DeleteAsync(tenantId, id, ct) ? NoContent() : NotFound();
    }

    [HttpDelete("groups/{id:guid}")]
    public async Task<IActionResult> DeleteGroup(Guid id, CancellationToken ct)
    {
        if (GetTenant(write: true) is not Guid tenantId) return Forbid();
        return await _service.DeleteGroupAsync(tenantId, id, ct) ? NoContent() : NotFound();
    }

    private Guid? GetTenant(bool write = false)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || tenantId == Guid.Empty) return null;
        if (User.IsInRole("SYSTEM_ADMIN") || User.IsInRole("TENANT_ADMIN") || User.HasClaim("permission", "DOCUMENT_CONFIG_MANAGE")) return tenantId;
        return !write && (User.HasClaim("permission", "DMS.DOCUMENTS.READ") || User.HasClaim("permission", "DOCUMENT_VIEW")
            || User.HasClaim("permission", "DMS.DOCUMENTS.MANAGE")) ? tenantId : null;
    }

    private static bool ValidPage(int pageNumber, int pageSize)
        => pageNumber > 0 && pageSize is >= 1 and <= 1000 && (pageNumber - 1L) * pageSize <= int.MaxValue;
}
