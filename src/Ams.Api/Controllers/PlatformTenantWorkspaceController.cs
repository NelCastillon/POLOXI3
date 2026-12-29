using Ams.Application.Abstractions.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize(Policy = "PlatformAdmin")]
[Route("api/platform/tenants/{tenantId:guid}")]
public sealed class PlatformTenantWorkspaceController(ITenantService tenants, IUserService users, IAuditService audit, ITenantBrandingService branding, IConfigurationService configuration) : ControllerBase
{
    [HttpGet("users")]
    public async Task<IActionResult> Users(Guid tenantId, int pageNumber = 1, int pageSize = 100, CancellationToken cancellationToken = default)
    {
        if (await tenants.GetByIdAsync(tenantId, cancellationToken) is null) return NotFound();
        return Ok(await users.SearchAsync(tenantId, null, Math.Max(1, pageNumber), Math.Clamp(pageSize, 1, 100), cancellationToken));
    }

    [HttpGet("audit")]
    public async Task<IActionResult> Audit(Guid tenantId, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
    {
        if (await tenants.GetByIdAsync(tenantId, cancellationToken) is null) return NotFound();
        return Ok(await audit.SearchAsync(tenantId, null, Math.Max(1, pageNumber), Math.Clamp(pageSize, 1, 100), cancellationToken));
    }

    [HttpGet("branding")]
    public async Task<IActionResult> Branding(Guid tenantId, CancellationToken cancellationToken = default)
    {
        if (await tenants.GetByIdAsync(tenantId, cancellationToken) is null) return NotFound();
        return Ok(await branding.GetByTenantIdAsync(tenantId, cancellationToken));
    }

    [HttpPut("branding")]
    public async Task<IActionResult> UpdateBranding(Guid tenantId, Ams.Application.Features.Tenants.UpdateTenantBrandingRequest request, CancellationToken cancellationToken)
    {
        if (await tenants.GetByIdAsync(tenantId, cancellationToken) is null) return NotFound();
        await branding.UpdateAsync(tenantId, request, cancellationToken);
        return NoContent();
    }

    [HttpPost("branding/reset")]
    public async Task<IActionResult> ResetBranding(Guid tenantId, CancellationToken cancellationToken)
    {
        if (await tenants.GetByIdAsync(tenantId, cancellationToken) is null) return NotFound();
        await branding.ResetToDefaultsAsync(tenantId, cancellationToken);
        return NoContent();
    }

    [HttpGet("configuration")]
    public async Task<IActionResult> Configuration(Guid tenantId, CancellationToken cancellationToken)
    {
        if (await tenants.GetByIdAsync(tenantId, cancellationToken) is null) return NotFound();
        return Ok(await configuration.GetTenantSettingsAsync(tenantId, cancellationToken));
    }

    [HttpPut("configuration")]
    public async Task<IActionResult> SaveConfiguration(Guid tenantId, List<UpsertTenantSettingRequest> requests, CancellationToken cancellationToken)
    {
        if (await tenants.GetByIdAsync(tenantId, cancellationToken) is null) return NotFound();
        foreach (var request in requests) await configuration.UpsertTenantSettingAsync(tenantId, request.SettingKey, request.SettingValue, cancellationToken);
        return NoContent();
    }
}
