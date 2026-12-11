using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Contacts;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public sealed class ContactsController : ControllerBase
{
    private readonly IContactService _service;

    public ContactsController(IContactService service) => _service = service;

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateContactRequest request, CancellationToken cancellationToken)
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

    [HttpGet("by-account/{accountId:guid}")]
    public async Task<IActionResult> GetByAccount(Guid accountId, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => Ok(await _service.GetByAccountIdAsync(accountId, pageNumber, pageSize, cancellationToken));

    [HttpGet("{id:guid}/workflow-events")]
    public async Task<IActionResult> GetWorkflowEvents(Guid id, CancellationToken cancellationToken)
        => Ok(await _service.GetWorkflowEventsAsync(id, cancellationToken));

    [HttpPost("{id:guid}/workflow-events")]
    public async Task<IActionResult> CreateWorkflowEvent(Guid id, [FromBody] CreateContactWorkflowEventRequest request, CancellationToken cancellationToken)
    {
        request.ContactId = id;
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        return Ok(await _service.CreateWorkflowEventAsync(request, cancellationToken));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateContactRequest request, CancellationToken cancellationToken)
    {
        request.ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _service.UpdateAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, [FromQuery] Guid? userId, CancellationToken cancellationToken)
    {
        await _service.DeleteAsync(id, AuthenticatedRequestContext.GetUserId(User), cancellationToken);
        return NoContent();
    }
}
