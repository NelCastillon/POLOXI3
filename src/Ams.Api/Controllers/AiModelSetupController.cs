using Ams.Api.Security;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.AiConfig;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController, Route("api/ai-model-setup"), Authorize(Policy = IntelligencePolicies.Configure)]
public sealed class AiModelSetupController(IAiModelSetupRepository repository) : ControllerBase
{
    private Guid TenantId => AuthenticatedRequestContext.GetTenantId(User) ?? throw new UnauthorizedAccessException("An authenticated tenant is required.");
    private Guid UserId => AuthenticatedRequestContext.GetUserId(User) ?? throw new UnauthorizedAccessException("An authenticated user is required.");
    [HttpGet] public async Task<IActionResult> Get(CancellationToken ct) => Ok(await repository.GetAsync(TenantId, ct));
    [HttpPost("models")] public async Task<IActionResult> CreateModel(ModelSetupModelRequest request, CancellationToken ct) { await repository.SaveModelAsync(TenantId, UserId, null, request, ct); return NoContent(); }
    [HttpPut("models/{id:guid}")] public async Task<IActionResult> UpdateModel(Guid id, ModelSetupModelRequest request, CancellationToken ct) { await repository.SaveModelAsync(TenantId, UserId, id, request, ct); return NoContent(); }
    [HttpPost("modules")] public async Task<IActionResult> CreateModule(ModuleModelSetupRequest request, CancellationToken ct) { await repository.SaveModuleAsync(TenantId, UserId, null, request, ct); return NoContent(); }
    [HttpPut("modules/{id:guid}")] public async Task<IActionResult> UpdateModule(Guid id, ModuleModelSetupRequest request, CancellationToken ct) { await repository.SaveModuleAsync(TenantId, UserId, id, request, ct); return NoContent(); }
    [HttpDelete("{kind}/{id:guid}")]
    public async Task<IActionResult> Delete(string kind, Guid id, [FromBody] ModelSetupDeleteRequest request, CancellationToken ct)
    {
        if (kind is not ("models" or "modules")) return BadRequest("Unknown setup type.");
        await repository.DeleteAsync(TenantId, UserId, id, kind == "models", request.RowVersion, ct);
        return NoContent();
    }
}
public sealed class ModelSetupDeleteRequest
{
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MinLength(8), System.ComponentModel.DataAnnotations.MaxLength(8)]
    public byte[] RowVersion { get; set; } = [];
}
