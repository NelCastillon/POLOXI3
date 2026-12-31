using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Documents;
using Ams.Application.Features.Operations;
using Xunit;

namespace Ams.Application.Tests;

public sealed class AcordFormOptionsTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Store _store = new();

    [Fact]
    public async Task CreatePersistsCanonicalOptions()
    {
        var service = new AcordFormService(_store, _store);
        await service.CreateAsync(Create(" commercial auto ", " blank "));
        Assert.Equal(_tenantId, _store.LookupTenant);
        Assert.Equal("AcordFormStatus", _store.LookupGroup);
        Assert.Equal("Commercial Auto", _store.Created?.LineOfBusiness);
        Assert.Equal("Blank", _store.Created?.Status);
    }

    [Fact]
    public async Task CreateRejectsUnconfiguredLineOfBusinessBeforeWriting()
    {
        var service = new AcordFormService(_store, _store);
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(Create("Unconfigured", "Blank")));
        Assert.Null(_store.Created);
    }

    [Fact]
    public async Task UpdateRejectsUnconfiguredStatusBeforeWriting()
    {
        var service = new AcordFormService(_store, _store);
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateStatusAsync(_tenantId, new(Guid.NewGuid(), "Unconfigured", null)));
        Assert.Null(_store.Updated);
    }

    private CreateAcordFormRequest Create(string line, string status)
        => new(_tenantId, "25", "Certificate", line, "2020/01", status, null, false, null, null, null, null, null);

    private sealed class Store : IAcordFormRepository, IOperationalOptionRepository
    {
        public CreateAcordFormRequest? Created { get; private set; }
        public UpdateAcordFormStatusRequest? Updated { get; private set; }
        public Guid LookupTenant { get; private set; }
        public string? LookupGroup { get; private set; }

        public Task<IReadOnlyList<OperationalOptionDto>> GetByGroupAsync(Guid tenantId, string optionGroupCode, CancellationToken cancellationToken)
        {
            LookupTenant = tenantId;
            LookupGroup = optionGroupCode;
            return Task.FromResult<IReadOnlyList<OperationalOptionDto>>([new(Guid.NewGuid(), tenantId, optionGroupCode, "Blank", "Blank", null, "{}", 10, true)]);
        }

        public Task<IReadOnlyList<string>> GetActiveLinesOfBusinessAsync(Guid tenantId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<string>>(["Commercial Auto"]);

        public Task<Guid> CreateAsync(CreateAcordFormRequest request, CancellationToken cancellationToken)
        {
            Created = request;
            return Task.FromResult(Guid.NewGuid());
        }

        public Task<bool> UpdateStatusAsync(Guid tenantId, UpdateAcordFormStatusRequest request, CancellationToken cancellationToken)
        {
            Updated = request;
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<AcordFormDto>> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AcordFormDto?> GetByIdAsync(Guid tenantId, Guid acordFormId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
