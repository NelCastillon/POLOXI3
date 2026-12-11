using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.SubscriptionConfig;
using Ams.Application.Features.TenantSettings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize(Policy = "PlatformAdmin")]
[Route("api/platform/tenants/{tenantId:guid}/subscription-settings")]
public sealed class PlatformSubscriptionSettingsController(
    ITenantService tenants,
    ISubscriptionConfigService configuration,
    ISubscriptionSettingsWorkflowService workflow) : ControllerBase
{
    private async Task<bool> CanManageAsync(Guid tenantId, CancellationToken ct)
        => User.IsInRole("SYSTEM_ADMIN") && AuthenticatedRequestContext.GetUserId(User) is { } actor && actor != Guid.Empty
            && tenantId != Guid.Empty && await tenants.GetByIdAsync(tenantId, ct) is not null;

    [HttpGet("config")]
    public async Task<IActionResult> Search(Guid tenantId, [FromQuery] string kind, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        if (!await CanManageAsync(tenantId, ct)) return Forbid();
        return Ok(await configuration.SearchAsync(tenantId, kind, searchTerm, pageNumber, pageSize, ct));
    }

    [HttpPost("config")]
    public async Task<IActionResult> CreateConfig(Guid tenantId, CreateSubscriptionConfigItemRequest request, CancellationToken ct)
    {
        if (!await CanManageAsync(tenantId, ct)) return Forbid();
        if (request.TenantId != tenantId) return BadRequest("The request tenant must match the selected agency.");
        return Ok(new { Id = await configuration.CreateAsync(request, ct) });
    }

    [HttpPut("config/{id:guid}")]
    public async Task<IActionResult> UpdateConfig(Guid tenantId, Guid id, UpdateSubscriptionConfigItemRequest request, CancellationToken ct)
    {
        if (!await CanManageAsync(tenantId, ct)) return Forbid();
        if ((await configuration.GetByIdAsync(id, ct))?.TenantId != tenantId) return NotFound();
        await configuration.UpdateAsync(id, request, ct);
        return NoContent();
    }

    [HttpDelete("config/{id:guid}")]
    public async Task<IActionResult> DeleteConfig(Guid tenantId, Guid id, CancellationToken ct)
    {
        if (!await CanManageAsync(tenantId, ct)) return Forbid();
        if ((await configuration.GetByIdAsync(id, ct))?.TenantId != tenantId) return NotFound();
        await configuration.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpGet("workflow/{pageCode}")]
    public async Task<IActionResult> GetWorkflow(Guid tenantId, string pageCode, CancellationToken ct)
    {
        if (!await CanManageAsync(tenantId, ct)) return Forbid();
        return Ok(await workflow.GetByPageAsync(tenantId, pageCode, ct));
    }

    [HttpPost("workflow/{pageCode}")]
    public async Task<IActionResult> CreateWorkflow(Guid tenantId, string pageCode, CreateSubscriptionSettingsWorkflowItemRequest request, CancellationToken ct)
    {
        if (!await CanManageAsync(tenantId, ct)) return Forbid();
        if (request.TenantId != tenantId || request.PageCode != pageCode) return BadRequest("The request must match the selected agency and page.");
        var scoped = new CreateSubscriptionSettingsWorkflowItemRequest
        {
            TenantId = tenantId, PageCode = pageCode, Title = request.Title, Description = request.Description,
            Category = request.Category, Stage = request.Stage, Status = request.Status, Priority = request.Priority,
            OwnerName = request.OwnerName, DueDateUtc = request.DueDateUtc, RiskCode = request.RiskCode,
            ControlCode = request.ControlCode, SortOrder = request.SortOrder, CreatedByUserId = AuthenticatedRequestContext.GetUserId(User)
        };
        return Ok(new { Id = await workflow.CreateAsync(scoped, ct) });
    }

    [HttpPut("workflow/{pageCode}/{id:guid}")]
    public async Task<IActionResult> UpdateWorkflow(Guid tenantId, string pageCode, Guid id, UpdateSubscriptionSettingsWorkflowItemRequest request, CancellationToken ct)
    {
        if (!await CanManageAsync(tenantId, ct)) return Forbid();
        if (!await OwnsWorkflowAsync(tenantId, pageCode, id, ct)) return NotFound();
        var scoped = new UpdateSubscriptionSettingsWorkflowItemRequest
        {
            Title = request.Title, Description = request.Description, Category = request.Category, Stage = request.Stage,
            Status = request.Status, Priority = request.Priority, OwnerName = request.OwnerName, DueDateUtc = request.DueDateUtc,
            RiskCode = request.RiskCode, ControlCode = request.ControlCode, SortOrder = request.SortOrder,
            ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User)
        };
        await workflow.UpdateAsync(id, scoped, ct);
        return NoContent();
    }

    [HttpPatch("workflow/{pageCode}/{id:guid}/advance")]
    public async Task<IActionResult> AdvanceWorkflow(Guid tenantId, string pageCode, Guid id, AdvanceSubscriptionSettingsWorkflowRequest request, CancellationToken ct)
    {
        if (!await CanManageAsync(tenantId, ct)) return Forbid();
        if (!await OwnsWorkflowAsync(tenantId, pageCode, id, ct)) return NotFound();
        await workflow.AdvanceAsync(id, new() { Stage = request.Stage, Status = request.Status, ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User) }, ct);
        return NoContent();
    }

    [HttpDelete("workflow/{pageCode}/{id:guid}")]
    public async Task<IActionResult> DeleteWorkflow(Guid tenantId, string pageCode, Guid id, CancellationToken ct)
    {
        if (!await CanManageAsync(tenantId, ct)) return Forbid();
        if (!await OwnsWorkflowAsync(tenantId, pageCode, id, ct)) return NotFound();
        await workflow.DeleteAsync(id, AuthenticatedRequestContext.GetUserId(User), ct);
        return NoContent();
    }

    private async Task<bool> OwnsWorkflowAsync(Guid tenantId, string pageCode, Guid id, CancellationToken ct)
        => (await workflow.GetByPageAsync(tenantId, pageCode, ct)).Any(x => x.WorkflowItemId == id && x.TenantId == tenantId && x.PageCode == pageCode);
}
