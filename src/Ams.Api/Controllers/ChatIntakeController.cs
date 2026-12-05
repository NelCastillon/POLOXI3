using Ams.Api.Security;
using Ams.Application.Abstractions.Services;
using Ams.Application.Features.ChatIntake;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Route("api/chat-intake")]
[Authorize(Policy = DocumentIntakePolicies.Read)]
[ChatIntakeRecordAccess]
public sealed class ChatIntakeController(IChatIntakeService service) : ControllerBase
{
    private Guid TenantId => AuthenticatedRequestContext.GetTenantId(User) ?? throw new UnauthorizedAccessException("An authenticated tenant is required.");
    private Guid UserId => AuthenticatedRequestContext.GetUserId(User) ?? throw new UnauthorizedAccessException("An authenticated user is required.");

    [HttpGet("options")]
    public async Task<IActionResult> Options(CancellationToken ct) => Ok(await service.GetOptionsAsync(TenantId, ct));
    [HttpGet("models")]
    public async Task<IActionResult> Models(CancellationToken ct) => Ok(await service.GetModelsAsync(TenantId, ct));
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await service.ListAsync(TenantId, UserId, ct));
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var result = await service.GetAsync(TenantId, UserId, id, ct);
        return result is null ? NotFound() : Ok(result);
    }
    [HttpPost]
    [Authorize(Policy = DocumentIntakePolicies.Upload)]
    public async Task<IActionResult> Start(ChatIntakeStartRequest request, CancellationToken ct)
        => Ok(await service.StartAsync(TenantId, UserId, request, ct));
    [HttpPost("{id:guid}/analyze")]
    [Authorize(Policy = DocumentIntakePolicies.Review)]
    public async Task<IActionResult> Analyze(Guid id, ChatIntakeAnalyzeRequest request, CancellationToken ct)
        => Ok(await service.AnalyzeAsync(TenantId, UserId, id, request, ct));
    [HttpPut("{id:guid}/decisions")]
    [Authorize(Policy = DocumentIntakePolicies.Review)]
    public async Task<IActionResult> Update(Guid id, ChatIntakeDecisions request, CancellationToken ct)
        => Ok(await service.UpdateAsync(TenantId, UserId, id, request, ct));
    [HttpPost("{id:guid}/create")]
    [Authorize(Policy = DocumentIntakePolicies.Promote)]
    public async Task<IActionResult> Create(Guid id, ChatIntakeCreateRequest request, CancellationToken ct)
    {
        var draft = await service.GetAsync(TenantId, UserId, id, ct);
        if (draft is null) return NotFound();
        if (draft.Resolution.CreateNewAccount && !ChatIntakeAccess.CanCreateAccount(User)) return Forbid();
        if (draft.Facts.NewContact is not null && !ChatIntakeAccess.CanCreateAccount(User)) return Forbid();
        if (draft.Facts.DocumentIds.Count > 0 && !ChatIntakeAccess.CanLinkDocuments(User)) return Forbid();
        if (draft.Resolution.CreateNewOpportunity && !ChatIntakeAccess.CanCreateOpportunity(User)) return Forbid();
        if ((draft.Facts.ProducerName is not null || draft.Facts.CsrName is not null || draft.Facts.FollowUpTasks.Count > 0)
            && !ChatIntakeAccess.CanCreateOpportunity(User)) return Forbid();
        return Ok(await service.CreateAsync(TenantId, UserId, id, request, ct));
    }
}
