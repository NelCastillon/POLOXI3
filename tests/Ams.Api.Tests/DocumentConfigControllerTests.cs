using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.DocumentConfig;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class DocumentConfigControllerTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly TestService _service = new();

    [Fact]
    public async Task DocumentReaderCanLoadOwnTaxonomyButCannotMutateIt()
    {
        var controller = Create("DMS.DOCUMENTS.READ");
        Assert.IsType<OkObjectResult>(await controller.SearchGroups(_tenantId, null));
        Assert.IsType<ForbidResult>(await controller.DeleteGroup(Guid.NewGuid(), default));
        Assert.Null(_service.Target);
    }

    [Fact]
    public async Task ConfigurationManagerCannotUseAnotherTenantInQueryOrBody()
    {
        var controller = Create("DOCUMENT_CONFIG_MANAGE");
        var foreignTenant = Guid.NewGuid();
        Assert.IsType<ForbidResult>(await controller.Search(foreignTenant, null, null));
        Assert.IsType<ForbidResult>(await controller.CreateGroup(new(foreignTenant, "GROUP", "Group", null, null, null, 0), default));
    }

    [Fact]
    public async Task DeleteUsesTheAuthenticatedTenantAndReportsAnUnchangedRecord()
    {
        var id = Guid.NewGuid();
        Assert.IsType<NotFoundResult>(await Create("DOCUMENT_CONFIG_MANAGE").DeleteGroup(id, default));
        Assert.Equal((_tenantId, id), _service.Target);
    }

    [Fact]
    public async Task DetailLookupUsesTheAuthenticatedTenant()
    {
        var id = Guid.NewGuid();
        Assert.IsType<NotFoundResult>(await Create("DOCUMENT_VIEW").GetById(id, default));
        Assert.Equal((_tenantId, id), _service.Target);
    }

    [Fact]
    public async Task PaginationCannotOverflowRepositoryOffset()
        => Assert.IsType<BadRequestObjectResult>(await Create("DOCUMENT_VIEW").Search(_tenantId, null, null, int.MaxValue, 1000));

    private DocumentConfigController Create(string permission) => new(_service)
    {
        ControllerContext = new()
        {
            HttpContext = new DefaultHttpContext
            {
                User = new(new ClaimsIdentity([new("tenant_id", _tenantId.ToString()), new("permission", permission)], "Test"))
            }
        }
    };

    private sealed class TestService : IDocumentConfigService
    {
        public (Guid TenantId, Guid Id)? Target { get; private set; }

        public Task<DocumentConfigItemDto?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct)
        {
            Target = (tenantId, id);
            return Task.FromResult<DocumentConfigItemDto?>(null);
        }

        public Task<bool> DeleteGroupAsync(Guid tenantId, Guid id, CancellationToken ct)
        {
            Target = (tenantId, id);
            return Task.FromResult(false);
        }

        public Task<PagedResult<DocumentConfigItemDto>> SearchGroupsAsync(Guid tenantId, string? searchTerm, int pageNumber, int pageSize, CancellationToken ct)
            => Task.FromResult(new PagedResult<DocumentConfigItemDto>());

        public Task<PagedResult<DocumentConfigItemDto>> SearchAsync(Guid tenantId, string? kind, string? searchTerm, int pageNumber, int pageSize, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid> CreateAsync(CreateDocumentConfigItemRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid> CreateGroupAsync(CreateDocumentGroupRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> UpdateAsync(Guid tenantId, Guid id, UpdateDocumentConfigItemRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> UpdateGroupAsync(Guid tenantId, Guid id, UpdateDocumentGroupRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(Guid tenantId, Guid id, CancellationToken ct) => throw new NotSupportedException();
    }
}
