using Ams.Application.Abstractions.Services;
using Ams.Application.Features.AccountNotes;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/client/account-notes")]
public sealed class AccountNotesController : ControllerBase
{
    private readonly IAccountNoteService _service;

    public AccountNotesController(IAccountNoteService service) => _service = service;

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateAccountNoteRequest request, CancellationToken cancellationToken)
    {
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        return Ok(await _service.CreateAsync(request, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item is null ? NotFound() : Ok(item);
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => Ok(await _service.SearchAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken));
}
