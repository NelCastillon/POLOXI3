using System.Security.Claims;
using System.Text.Encodings.Web;
using Ams.Api.Controllers;
using Ams.Api.Security;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Iam;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Api.Tests;

public sealed class IamAuthorizationTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ActorId = Guid.NewGuid();

    [Theory]
    [InlineData("NAV_ALL")]
    [InlineData("ROLE_MANAGE")]
    public async Task CreatingPermission_RequiresPermissionManagement(string permission)
    {
        var controller = CreateIamController(permission);
        var result = await controller.CreatePermission(new CreatePermissionRequest { TenantId = TenantId }, default);
        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public async Task CreatingPermission_RejectsDifferentTenantAndUsesAuthenticatedActor()
    {
        var service = new CapturingPermissionService();
        var controller = CreateIamController("PERMISSION_MANAGE", service);
        var request = new CreatePermissionRequest { TenantId = Guid.NewGuid(), PermissionCode = "DOCUMENT_REVIEW", CreatedByUserId = Guid.NewGuid() };

        Assert.IsType<ForbidResult>(await controller.CreatePermission(request, default));
        Assert.Null(service.CreatedRequest);

        request.TenantId = TenantId;
        Assert.IsType<OkObjectResult>(await controller.CreatePermission(request, default));
        Assert.Equal(ActorId, service.CreatedRequest?.CreatedByUserId);
    }

    [Fact]
    public async Task CreatingRole_RejectsReservedRoleCode()
    {
        var controller = new RolesController(null!) { ControllerContext = CreateControllerContext("ROLE_MANAGE") };
        var request = new CreateRoleRequest { TenantId = TenantId, RoleCode = " tenant_admin " };
        Assert.IsType<BadRequestObjectResult>(await controller.Create(request, default));
    }

    [Theory]
    [InlineData("ROLE_MANAGE", true)]
    [InlineData("AUDIT_VIEW", false)]
    public async Task AuditReads_RequireBothAuditPermissionAndSameTenant(string permission, bool sameTenant)
    {
        var controller = new UserAuditTrailController(null!) { ControllerContext = CreateControllerContext(permission) };
        var tenant = sameTenant ? TenantId : Guid.NewGuid();

        Assert.IsType<ForbidResult>(await controller.Search(new() { TenantId = tenant }));
        Assert.IsType<ForbidResult>(await controller.GetSummary(tenant));
        Assert.IsType<ForbidResult>(await controller.GetActionTypes(tenant));
        Assert.IsType<ForbidResult>(await controller.GetById(Guid.NewGuid(), tenant));
    }

    [Fact]
    public async Task BranchWrites_RejectUsersWithoutAgencyManagement()
    {
        var controller = new BranchesController(null!) { ControllerContext = CreateControllerContext("USER_MANAGE") };
        var id = Guid.NewGuid();

        Assert.IsType<ForbidResult>(await controller.Create(new(TenantId, "B", "Branch", null, null, null), default));
        Assert.IsType<ForbidResult>(await controller.Update(id, new("B", "Branch", null, null, null, true), default));
        Assert.IsType<ForbidResult>(await controller.Delete(id, default));
    }

    [Fact]
    public async Task RemovingScope_PassesAuthenticatedTenantAndRouteParentToPersistence()
    {
        var service = new CapturingUserPermissionService();
        var controller = CreateIamController("PERMISSION_MANAGE", userPermissionService: service);
        var parentId = Guid.NewGuid();
        var scopeId = Guid.NewGuid();

        Assert.IsType<NotFoundResult>(await controller.RemovePermissionScope(parentId, scopeId, default));
        Assert.Equal((TenantId, parentId, scopeId), service.RemovedScope);

        service.Removed = true;
        Assert.IsType<NoContentResult>(await controller.RemovePermissionScope(parentId, scopeId, default));
    }

    [Fact]
    public async Task BearerAuthentication_RejectsUnavailableSessionBeforeLoadingAccount()
    {
        var tokens = new ApiAccessTokenService(new EphemeralDataProtectionProvider(), TimeProvider.System);
        var sessions = new UnavailableSessionRepository();
        var sessionId = Guid.NewGuid();
        var token = tokens.Issue(new AuthenticatedUserDto { UserId = ActorId, TenantId = TenantId, UserName = "verified-user" }, sessionId, out _);
        var handler = new ApiBearerAuthenticationHandler(new TestAuthenticationOptions(), NullLoggerFactory.Instance, UrlEncoder.Default, tokens, null!, null!, sessions);
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = $"Bearer {token}";
        await handler.InitializeAsync(new AuthenticationScheme(ApiAccessTokenService.Scheme, null, typeof(ApiBearerAuthenticationHandler)), context);

        var result = await handler.AuthenticateAsync();

        Assert.False(result.Succeeded);
        Assert.Equal("Session is unavailable.", result.Failure?.Message);
        Assert.Equal((TenantId, ActorId, sessionId), sessions.CheckedSession);
    }

    private static IamController CreateIamController(string permission, IPermissionService? permissionService = null, IUserPermissionService? userPermissionService = null)
        => new(permissionService!, null!, null!, null!, null!, null!, userPermissionService!, null!, null!)
        {
            ControllerContext = CreateControllerContext(permission)
        };

    private static ControllerContext CreateControllerContext(string permission)
        => new()
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([
                    new Claim("tenant_id", TenantId.ToString()),
                    new Claim(ClaimTypes.NameIdentifier, ActorId.ToString()),
                    new Claim("permission", permission)
                ], "Test"))
            }
        };

    private sealed class TestAuthenticationOptions : IOptionsMonitor<AuthenticationSchemeOptions>
    {
        public AuthenticationSchemeOptions CurrentValue { get; } = new();
        public AuthenticationSchemeOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<AuthenticationSchemeOptions, string?> listener) => null;
    }

    private sealed class UnavailableSessionRepository : IUserSessionRepository
    {
        public (Guid TenantId, Guid UserId, Guid SessionId) CheckedSession { get; private set; }

        public Task<bool> IsActiveApiSessionAsync(Guid sessionId, Guid tenantId, Guid userId, CancellationToken cancellationToken)
        {
            CheckedSession = (tenantId, userId, sessionId);
            return Task.FromResult(false);
        }

        public Task CreateApiSessionAsync(Guid sessionId, Guid tenantId, Guid userId, DateTime expiresUtc, string? ipAddress, string? userAgent, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<UserSessionDto?> GetByIdAsync(Guid sessionId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<PagedResult<UserSessionDto>> SearchAsync(Guid tenantId, Guid? userId, string? searchTerm, int pageNumber, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> RevokeAsync(Guid tenantId, Guid sessionId, string? reason, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RevokeAllAsync(Guid tenantId, Guid? userId, string? reason, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class CapturingUserPermissionService : IUserPermissionService
    {
        public (Guid TenantId, Guid ParentId, Guid ScopeId) RemovedScope { get; private set; }
        public bool Removed { get; set; }

        public Task<bool> RemoveScopeAsync(Guid tenantId, Guid userPermissionId, Guid userPermissionScopeId, CancellationToken cancellationToken)
        {
            RemovedScope = (tenantId, userPermissionId, userPermissionScopeId);
            return Task.FromResult(Removed);
        }

        public Task<PagedResult<UserPermissionDto>> SearchAsync(Guid tenantId, Guid? userId, Guid? permissionId, bool? isGranted, string? searchTerm, int pageNumber, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Guid> GrantAsync(GrantUserPermissionRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpdateAsync(UpdateUserPermissionRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RevokeAsync(Guid userPermissionId, Guid? revokedByUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserPermissionScopeDto>> GetScopesAsync(Guid userPermissionId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Guid> AddScopeAsync(AddPermissionScopeRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PermissionConflictDto>> ValidateConflictsAsync(Guid tenantId, Guid? userId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PermissionScopePreviewDto>> PreviewEffectiveScopeAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class CapturingPermissionService : IPermissionService
    {
        public CreatePermissionRequest? CreatedRequest { get; private set; }

        public Task<Guid> CreateAsync(CreatePermissionRequest request, CancellationToken cancellationToken)
        {
            CreatedRequest = request;
            return Task.FromResult(Guid.NewGuid());
        }

        public Task<PermissionDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<PagedResult<PermissionDto>> SearchAsync(Guid tenantId, string? searchTerm, string? resourceCode, int pageNumber, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeactivateAsync(Guid permissionId, Guid? modifiedByUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IEnumerable<RolePermissionDto>> GetByRoleAsync(Guid roleId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IEnumerable<RolePermissionDto>> GetByPermissionAsync(Guid permissionId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Guid> AssignToRoleAsync(AssignRolePermissionRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RevokeFromRoleAsync(RevokeRolePermissionRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<RolePermissionMatrixDto> GetMatrixAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
