using Ams.Application.Abstractions.Services;
using Ams.Application.Features.Commissions;
using Ams.Api.Security;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Route("api/commissions/payout-statements")]
public sealed class CommissionPayoutStatementsController : ControllerBase
{
    private readonly ICommissionPayoutStatementService _service;

    public CommissionPayoutStatementsController(ICommissionPayoutStatementService service)
    {
        _service = service;
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        return item is null ? NotFound() : Ok(item);
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] string? statusCode = null, [FromQuery] Guid? payeeId = null, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
    {
        var result = await _service.SearchAsync(tenantId, searchTerm, statusCode, payeeId, pageNumber, pageSize, cancellationToken);
        return Ok(result);
    }

    [HttpPost("seed")]
    public async Task<IActionResult> EnsureSeed([FromQuery] Guid tenantId, [FromQuery] Guid? createdByUserId = null, CancellationToken cancellationToken = default)
    {
        await _service.EnsureSeedAsync(tenantId, createdByUserId, cancellationToken);
        return NoContent();
    }

    [HttpPost]
    public IActionResult Create([FromBody] CreateCommissionPayoutStatementRequest request)
        => BadRequest("Generate a draft statement from earned transactions and approved payables, then review and issue it.");

    [HttpGet("{id:guid}/items")]
    public async Task<IActionResult> GetItems(Guid id, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => Ok(await _service.GetItemsAsync(tenantId, id, cancellationToken));

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateCommissionPayoutStatementRequest request, CancellationToken cancellationToken)
    {
        request.ModifiedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _service.UpdateAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpPost("generate")]
    public async Task<IActionResult> Generate([FromBody] GenerateCommissionPayoutStatementsRequest request, CancellationToken cancellationToken)
    {
        request.CreatedByUserId = AuthenticatedRequestContext.GetUserId(User);
        return Ok(await _service.GenerateAsync(request, cancellationToken));
    }
}
