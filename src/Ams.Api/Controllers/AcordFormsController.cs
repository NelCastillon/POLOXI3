using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Documents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public sealed class AcordFormsController : ControllerBase
{
    private readonly IAcordFormService _service;

    public AcordFormsController(IAcordFormService service) => _service = service;

    [HttpGet]
    public async Task<IActionResult> GetByTenant([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => AuthenticatedRequestContext.GetTenantId(User) == tenantId && CanRead()
            ? Ok(await _service.GetByTenantAsync(tenantId, cancellationToken)) : Forbid();

    [HttpGet("options")]
    public async Task<IActionResult> GetOptions(CancellationToken cancellationToken)
        => AuthenticatedRequestContext.GetTenantId(User) is Guid tenantId && CanRead()
            ? Ok(await _service.GetOptionsAsync(tenantId, cancellationToken)) : Forbid();

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || !CanRead()) return Forbid();
        var item = await _service.GetByIdAsync(tenantId, id, cancellationToken);
        return item is null ? NotFound() : Ok(item);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateAcordFormRequest request, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) != request.TenantId || !CanWrite("DMS.DOCUMENTS.UPLOAD")) return Forbid();
        try
        {
            return Ok(await _service.CreateAsync(request with
            {
                CreatedByUserId = AuthenticatedRequestContext.GetUserId(User),
                AiPrefilled = false,
                PrefillFieldCount = null,
                PrefillConfidence = null
            }, cancellationToken));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new ProblemDetails { Detail = ex.Message });
        }
    }

    [HttpPost("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] UpdateAcordFormStatusRequest request, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || !CanWrite("DMS.DOCUMENTS.UPDATE")) return Forbid();
        try
        {
            var updated = await _service.UpdateStatusAsync(tenantId,
                request with { AcordFormId = id, ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User) }, cancellationToken);
            return updated ? NoContent() : NotFound();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new ProblemDetails { Detail = ex.Message });
        }
    }

    [HttpPost("{id:guid}/prefill")]
    public IActionResult Prefill(Guid id)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is null || !CanWrite("DMS.DOCUMENTS.UPDATE")) return Forbid();
        return StatusCode(501, new ProblemDetails { Detail = "Form prefill is not available from this endpoint." });
    }

    private bool CanRead() => CanWrite("DMS.DOCUMENTS.READ") || User.HasClaim("permission", "DOCUMENT_VIEW");

    private bool CanWrite(string permission) => User.IsInRole("SYSTEM_ADMIN") || User.IsInRole("TENANT_ADMIN")
        || User.HasClaim("permission", "DMS.DOCUMENTS.MANAGE") || User.HasClaim("permission", permission);
}
