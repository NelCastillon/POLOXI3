using System.Security.Claims;
using Ams.Api.Controllers;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Documents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Ams.Api.Tests;

public sealed class DocumentPacketsControllerTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _actorId = Guid.NewGuid();
    private readonly TestService _service = new();

    [Fact]
    public async Task ForeignTenantCannotListPackets()
        => Assert.IsType<ForbidResult>(await Create("DMS.DOCUMENTS.READ").GetByTenant(Guid.NewGuid(), default));

    [Fact]
    public async Task ReadOnlyUserCannotAttachADocument()
    {
        var packetId = Guid.NewGuid();
        Assert.IsType<ForbidResult>(await Create("DMS.DOCUMENTS.READ").AddDocument(packetId, new(packetId, Guid.NewGuid(), false, null), default));
        Assert.Null(_service.Attachment);
    }

    [Fact]
    public async Task ManagePermissionDoesNotGrantPacketDeletion()
        => Assert.IsType<ForbidResult>(await Create("DMS.DOCUMENTS.MANAGE").Delete(Guid.NewGuid(), null, default));

    [Fact]
    public async Task AttachmentUsesAuthenticatedScopeAndReportsUnsuccessfulWrite()
    {
        var packetId = Guid.NewGuid();
        var request = new AddDocumentPacketDocumentRequest(packetId, Guid.NewGuid(), true, Guid.NewGuid());
        var result = await Create("DMS.DOCUMENTS.READ", "DMS.DOCUMENTS.UPDATE").AddDocument(packetId, request, default);
        Assert.IsType<ConflictObjectResult>(result);
        Assert.Equal(_tenantId, _service.AttachmentTenant);
        Assert.Equal(request with { CreatedByUserId = _actorId }, _service.Attachment);
    }

    [Fact]
    public async Task DuplicateMemberIdsAreRejectedBeforePersistence()
    {
        var packetId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        Assert.IsType<BadRequestObjectResult>(await Create("DMS.DOCUMENTS.UPDATE")
            .ReorderDocuments(packetId, new(packetId, [memberId, memberId], null), default));
    }

    [Fact]
    public async Task UnavailableTemplateIsRejectedAndSuppliedAuditValuesAreIgnored()
    {
        var request = new CreateDocumentPacketRequest(_tenantId, " Draft ", " TEMPLATE ", null, true, null, Guid.NewGuid());
        Assert.IsType<BadRequestObjectResult>(await Create("DMS.DOCUMENTS.UPLOAD").Create(request, default));
        Assert.Equal(request with { PacketName = "Draft", PacketType = "TEMPLATE", AiAssisted = false, CreatedByUserId = _actorId }, _service.Draft);
    }

    [Fact]
    public void UnsupportedProcessingDoesNotReportSuccess()
    {
        var controller = Create("DMS.DOCUMENTS.UPDATE");
        Assert.Equal(StatusCodes.Status501NotImplemented, Assert.IsType<ObjectResult>(controller.Send(Guid.NewGuid())).StatusCode);
        Assert.Equal(StatusCodes.Status501NotImplemented, Assert.IsType<ObjectResult>(controller.UpdateStatus(Guid.NewGuid())).StatusCode);
    }

    private DocumentPacketsController Create(params string[] permissions) => new(_service)
    {
        ControllerContext = new()
        {
            HttpContext = new DefaultHttpContext
            {
                User = new(new ClaimsIdentity([new("tenant_id", _tenantId.ToString()), new(ClaimTypes.NameIdentifier, _actorId.ToString()),
                    .. permissions.Select(permission => new Claim("permission", permission))], "Test"))
            }
        }
    };

    private sealed class TestService : IDocumentPacketService
    {
        public Guid AttachmentTenant { get; private set; }
        public AddDocumentPacketDocumentRequest? Attachment { get; private set; }
        public CreateDocumentPacketRequest? Draft { get; private set; }

        public Task<Guid?> AddDocumentAsync(Guid tenantId, AddDocumentPacketDocumentRequest request, CancellationToken cancellationToken)
        {
            AttachmentTenant = tenantId;
            Attachment = request;
            return Task.FromResult<Guid?>(null);
        }

        public Task<Guid> CreateAsync(CreateDocumentPacketRequest request, CancellationToken cancellationToken)
        {
            Draft = request;
            return Task.FromResult(Guid.Empty);
        }

        public Task<IReadOnlyList<DocumentPacketDto>> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DocumentPacketDto?> GetByIdAsync(Guid tenantId, Guid documentPacketId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> RemoveDocumentAsync(Guid tenantId, Guid packetDocumentId, Guid? modifiedByUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> ReorderDocumentsAsync(Guid tenantId, ReorderDocumentPacketDocumentsRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(Guid tenantId, Guid documentPacketId, Guid? modifiedByUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
