using Ams.Api.Security;
using Ams.Application.Features.Tenants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize(Policy = "PlatformAdmin")]
[Route("api/tenant-onboarding")]
public sealed class TenantOnboardingController(ITenantOnboardingService service) : ControllerBase
{
    [HttpPost("requests")]
    [AllowAnonymous]
    [EnableRateLimiting("PublicOnboarding")]
    public async Task<IActionResult> Submit(SubmitTenantOnboardingRequest request, CancellationToken cancellationToken)
    {
        await service.SubmitAsync(request, cancellationToken);
        return Accepted(new { message = "Verification email queued. Verify your email to request platform review. No application access has been granted." });
    }

    [HttpPost("verify")]
    [AllowAnonymous]
    [EnableRateLimiting("PublicOnboarding")]
    public async Task<IActionResult> Verify(VerifyTenantOnboardingRequest request, CancellationToken cancellationToken)
        => await service.VerifyAsync(request.Token, cancellationToken)
            ? Ok(new { message = "Email verified. Your request is awaiting platform review; provisioning and activation are still required." })
            : BadRequest(new { message = "Verification code is invalid, expired or already used." });

    [HttpGet("requests")]
    public async Task<IActionResult> Requests(CancellationToken cancellationToken)
        => Ok(await service.GetRequestsAsync(cancellationToken));

    [HttpPost("requests/{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id, ReviewTenantOnboardingRequest request, CancellationToken cancellationToken)
    {
        var actor = AuthenticatedRequestContext.GetUserId(User);
        if (actor is null || actor == Guid.Empty) return Forbid();
        await service.ReviewAsync(id, request, actor.Value, cancellationToken);
        return Ok(new { message = request.Approve ? "Approved and linked to an inactive Provisioning tenant in the registry. Administrator setup and activation remain required." : "Request rejected." });
    }

    [HttpPost("requests/{id:guid}/registry")]
    public async Task<IActionResult> CompleteRegistry(Guid id, CancellationToken cancellationToken)
    {
        var actor = AuthenticatedRequestContext.GetUserId(User);
        if (actor is null || actor == Guid.Empty) return Forbid();
        return Ok(new { tenantId = await service.CompleteRegistryAsync(id, actor.Value, cancellationToken) });
    }
}
