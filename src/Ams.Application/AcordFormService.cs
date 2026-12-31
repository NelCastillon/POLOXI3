using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Documents;
using Ams.Application.Features.Operations;

namespace Ams.Application;

public sealed class AcordFormService : IAcordFormService
{
    private readonly IAcordFormRepository _repository;
    private readonly IOperationalOptionRepository _options;

    public AcordFormService(IAcordFormRepository repository, IOperationalOptionRepository options)
    {
        _repository = repository;
        _options = options;
    }

    public async Task<AcordFormOptions> GetOptionsAsync(Guid tenantId, CancellationToken cancellationToken = default)
        => new(await GetStatusesAsync(tenantId, cancellationToken), await _repository.GetActiveLinesOfBusinessAsync(tenantId, cancellationToken));

    public Task<IReadOnlyList<AcordFormDto>> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
        => _repository.GetByTenantAsync(tenantId, cancellationToken);

    public Task<AcordFormDto?> GetByIdAsync(Guid tenantId, Guid acordFormId, CancellationToken cancellationToken = default)
        => _repository.GetByIdAsync(tenantId, acordFormId, cancellationToken);

    public async Task<Guid> CreateAsync(CreateAcordFormRequest request, CancellationToken cancellationToken = default)
    {
        var options = await GetOptionsAsync(request.TenantId, cancellationToken);
        var status = RequireStatus(options.Statuses, request.Status);
        var line = options.LinesOfBusiness.FirstOrDefault(x => string.Equals(x, request.LineOfBusiness?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("Select an active line of business configured for this tenant.");
        return await _repository.CreateAsync(request with { Status = status, LineOfBusiness = line }, cancellationToken);
    }

    public async Task<bool> UpdateStatusAsync(Guid tenantId, UpdateAcordFormStatusRequest request, CancellationToken cancellationToken = default)
    {
        var status = RequireStatus(await GetStatusesAsync(tenantId, cancellationToken), request.Status);
        return await _repository.UpdateStatusAsync(tenantId, request with { Status = status }, cancellationToken);
    }

    private async Task<IReadOnlyList<OperationalOptionDto>> GetStatusesAsync(Guid tenantId, CancellationToken cancellationToken)
        => (await _options.GetByGroupAsync(tenantId, "AcordFormStatus", cancellationToken))
            .Where(x => x.OptionCode.Length is > 0 and <= 50).ToList();

    private static string RequireStatus(IReadOnlyList<OperationalOptionDto> statuses, string status)
        => statuses.FirstOrDefault(x => string.Equals(x.OptionCode, status?.Trim(), StringComparison.OrdinalIgnoreCase))?.OptionCode
            ?? throw new ArgumentException("Select an active ACORD form status.");
}
