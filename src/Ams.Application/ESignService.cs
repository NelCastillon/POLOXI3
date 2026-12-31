using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Documents;

namespace Ams.Application;

public sealed class ESignService : IESignService
{
    private readonly IESignRepository _repository;
    private readonly IOperationalOptionRepository _options;

    public ESignService(IESignRepository repository, IOperationalOptionRepository options)
    {
        _repository = repository;
        _options = options;
    }

    public Task<IReadOnlyList<ESignRequestDto>> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
        => _repository.GetByTenantAsync(tenantId, cancellationToken);

    public Task<ESignRequestDto?> GetByIdAsync(Guid tenantId, Guid eSignRequestId, CancellationToken cancellationToken = default)
        => _repository.GetByIdAsync(tenantId, eSignRequestId, cancellationToken);

    public async Task<Guid> SendAsync(SendESignRequest request, CancellationToken cancellationToken = default)
    {
        if (request.TenantId == Guid.Empty || request.DocumentId == Guid.Empty || string.IsNullOrWhiteSpace(request.IdempotencyKey))
            throw new ArgumentException("Tenant, document, and idempotency key are required.");
        if (string.IsNullOrWhiteSpace(request.SignerName) || string.IsNullOrWhiteSpace(request.SignerEmail))
            throw new ArgumentException("Signer name and email are required.");
        if (request.DueDate <= DateTime.UtcNow)
            throw new ArgumentException("The signature due date must be in the future.");
        var priorities = await _options.GetByGroupAsync(request.TenantId, "WorkPriority", cancellationToken);
        var priority = priorities.FirstOrDefault(x => string.Equals(x.OptionCode, request.Priority, StringComparison.OrdinalIgnoreCase));
        if (priority is null)
            throw new ArgumentException("Select a configured work priority.");
        return await _repository.SendAsync(request with { SignerName = request.SignerName.Trim(), SignerEmail = request.SignerEmail.Trim(), Priority = priority.OptionCode, IdempotencyKey = request.IdempotencyKey.Trim() }, cancellationToken);
    }

    public Task<bool> VoidAsync(VoidESignRequest request, CancellationToken cancellationToken = default)
        => _repository.VoidAsync(request, cancellationToken);

    public Task ProcessDocuSignCallbackAsync(ProcessDocuSignCallbackRequest request, CancellationToken cancellationToken = default)
        => _repository.ProcessDocuSignCallbackAsync(request, cancellationToken);
}
