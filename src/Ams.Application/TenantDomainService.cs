using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Tenants;

namespace Ams.Application;

public sealed class TenantDomainService : ITenantDomainService
{
    private readonly ITenantDomainRepository _repository;
    private readonly ITenantDomainHosting _hosting;
    public TenantDomainService(ITenantDomainRepository repository, ITenantDomainHosting hosting)
    {
        _repository = repository;
        _hosting = hosting;
    }

    public Task<TenantDomainDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        => _repository.GetByIdAsync(id, cancellationToken);

    public Task<PagedResult<TenantDomainDto>> SearchByTenantAsync(Guid tenantId, string? searchTerm = null, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
        => _repository.SearchByTenantAsync(tenantId, searchTerm, Math.Max(1, pageNumber), Math.Clamp(pageSize, 1, 100), cancellationToken);

    public Task<PagedResult<TenantDomainDto>> SearchAllAsync(string? searchTerm = null, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
        => _repository.SearchAllAsync(searchTerm, Math.Max(1, pageNumber), Math.Clamp(pageSize, 1, 100), cancellationToken);

    public Task<Guid> CreateAsync(CreateTenantDomainRequest request, CancellationToken cancellationToken = default)
    {
        System.ComponentModel.DataAnnotations.Validator.ValidateObject(request, new(request), true);
        if (request.TenantId == Guid.Empty || request.IsPrimary)
            throw new System.ComponentModel.DataAnnotations.ValidationException("Select a tenant. New domains must be verified before becoming primary.");
        request.DomainName = TenantDomainValidation.NormalizeHost(request.DomainName);
        request.RedirectTarget = TenantDomainValidation.NormalizeRedirect(request.RedirectTarget, request.DomainName);
        return _repository.CreateAsync(request, cancellationToken);
    }

    public async Task UpdateRedirectAsync(Guid id, string? redirectTarget, string? notes = null, CancellationToken cancellationToken = default, Guid? actorUserId = null)
    {
        var domain = await RequireDomainAsync(id, cancellationToken);
        await _repository.UpdateRedirectAsync(id, TenantDomainValidation.NormalizeRedirect(redirectTarget, domain.DomainName), notes, cancellationToken, actorUserId);
    }

    public async Task SetPrimaryAsync(Guid tenantId, Guid domainId, CancellationToken cancellationToken = default, Guid? actorUserId = null)
    {
        var domain = await RequireDomainAsync(domainId, cancellationToken);
        if (domain.TenantId != tenantId) throw new System.ComponentModel.DataAnnotations.ValidationException("Domain does not belong to this tenant.");
        await _hosting.VerifyOwnershipAsync(domain, cancellationToken);
        await _repository.SetPrimaryAsync(tenantId, domainId, cancellationToken, actorUserId);
    }

    public async Task VerifyAsync(Guid id, CancellationToken cancellationToken = default, Guid? actorUserId = null)
    {
        var domain = await RequireDomainAsync(id, cancellationToken);
        await _hosting.VerifyOwnershipAsync(domain, cancellationToken);
        await _repository.VerifyAsync(id, cancellationToken, actorUserId);
    }

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default, Guid? actorUserId = null)
        => _repository.DeleteAsync(id, cancellationToken, actorUserId);

    private async Task<TenantDomainDto> RequireDomainAsync(Guid id, CancellationToken cancellationToken)
        => await _repository.GetByIdAsync(id, cancellationToken) ?? throw new System.ComponentModel.DataAnnotations.ValidationException("Domain not found.");
}
