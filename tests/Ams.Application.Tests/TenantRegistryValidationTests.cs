using System.ComponentModel.DataAnnotations;
using Ams.Application;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Tenants;
using Xunit;

namespace Ams.Application.Tests;

public sealed class TenantRegistryValidationTests
{
    [Theory]
    [InlineData(0, 0, 1, 1)]
    [InlineData(-1, 1000, 1, 100)]
    [InlineData(2, 25, 2, 25)]
    public async Task SearchNormalizesAndBoundsPaging(int page, int size, int expectedPage, int expectedSize)
    {
        var repository = new RecordingRepository();
        await new TenantService(repository).SearchAsync(" First Agency ", page, size);
        Assert.Equal(("First Agency", expectedPage, expectedSize), repository.Search);
    }

    [Theory]
    [InlineData("", "Shared")]
    [InlineData("Agency", "Dedicated")]
    public async Task UpdateRejectsInvalidIdentityAndUnsupportedIsolation(string name, string isolation)
    {
        var repository = new RecordingRepository();
        var request = ValidRequest();
        request.TenantName = name;
        request.IsolationMode = isolation;
        await Assert.ThrowsAsync<ValidationException>(() => new TenantService(repository).UpdateAsync(Guid.NewGuid(), request));
        Assert.False(repository.Updated);
    }

    [Fact]
    public async Task UpdateRequiresTenantIdAndPreservesAuditActor()
    {
        var repository = new RecordingRepository();
        var service = new TenantService(repository);
        var request = ValidRequest();
        request.ModifiedByUserId = Guid.NewGuid();
        await Assert.ThrowsAsync<ValidationException>(() => service.UpdateAsync(Guid.Empty, request));
        await service.UpdateAsync(Guid.NewGuid(), request);
        Assert.Equal(request.ModifiedByUserId, repository.Actor);
    }

    private static UpdateTenantRequest ValidRequest() => new() { TenantName = "Agency", PlanCode = "plan", RegionCode = "region" };

    private sealed class RecordingRepository : ITenantRepository
    {
        public (string? Term, int Page, int Size) Search { get; private set; }
        public bool Updated { get; private set; }
        public Guid? Actor { get; private set; }
        public Task<PagedResult<TenantDto>> SearchAsync(string? term, int pageNumber = 1, int pageSize = 25, CancellationToken cancellationToken = default)
        {
            Search = (term, pageNumber, pageSize);
            return Task.FromResult(new PagedResult<TenantDto>());
        }
        public Task UpdateAsync(Guid id, UpdateTenantRequest request, CancellationToken cancellationToken = default)
        {
            Updated = true;
            Actor = request.ModifiedByUserId;
            return Task.CompletedTask;
        }
        public Task<TenantDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Guid> CreateAsync(CreateTenantRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TenantReadinessDto?> GetReadinessAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetStatusAsync(Guid id, string statusCode, Guid? modifiedByUserId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
