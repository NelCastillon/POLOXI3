using Ams.Application.Abstractions.Services;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.Iam;
using Ams.Api.Security;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController, Authorize]
[Route("api/iam")]
public sealed class IamController : ControllerBase
{
    private readonly IPermissionService _permissionService;
    private readonly IUserRoleService _userRoleService;
    private readonly IUserScopeService _userScopeService;
    private readonly ISecurityPolicyService _securityPolicyService;
    private readonly IUserService _userService;
    private readonly IRoleBundleService _roleBundleService;
    private readonly IUserPermissionService _userPermissionService;
    private readonly IRoleService _roleService;
    private readonly ISqlConnectionFactory _connectionFactory;

    public IamController(
        IPermissionService permissionService,
        IUserRoleService userRoleService,
        IUserScopeService userScopeService,
        ISecurityPolicyService securityPolicyService,
        IUserService userService,
        IRoleBundleService roleBundleService,
        IUserPermissionService userPermissionService,
        IRoleService roleService,
        ISqlConnectionFactory connectionFactory)
    {
        _permissionService = permissionService;
        _userRoleService = userRoleService;
        _userScopeService = userScopeService;
        _securityPolicyService = securityPolicyService;
        _userService = userService;
        _roleBundleService = roleBundleService;
        _userPermissionService = userPermissionService;
        _roleService = roleService;
        _connectionFactory = connectionFactory;
    }

    private Guid TenantId => AuthenticatedRequestContext.GetTenantId(User) ?? Guid.Empty;
    private Guid? ActorId => AuthenticatedRequestContext.GetUserId(User);
    private bool ManagePermissions => AuthenticatedRequestContext.CanManagePermissions(User, TenantId);
    private bool ManageRoles => AuthenticatedRequestContext.CanManageRoles(User, TenantId);
    private bool ReadAccessConfiguration => ManageRoles || ManagePermissions;
    private bool CanReadSubject(Guid userId) => TenantId != Guid.Empty && (ActorId == userId || ReadAccessConfiguration);
    private bool CanReadCatalogItem(Guid tenantId) => TenantId != Guid.Empty && (tenantId == TenantId || tenantId == Guid.Empty);
    private async Task<bool> OwnsUserAsync(Guid id, CancellationToken ct)
        => (await _userService.GetByIdAsync(id, ct))?.TenantId == TenantId;

    private async Task<bool> CanUsePermissionAsync(Guid id, CancellationToken ct)
        => await _permissionService.GetByIdAsync(id, ct) is { IsActive: true } permission
            && (permission.TenantId == TenantId || permission.TenantId == Guid.Empty);

    private async Task<bool> OwnsRecordAsync(string sql, Guid id, CancellationToken ct)
    {
        using var connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(sql, new { id, TenantId }, cancellationToken: ct)) == 1;
    }

    private const string OwnedOverride = "SELECT COUNT(1) FROM IAM.UserPermission p JOIN IAM.[User] u ON u.TenantId=p.TenantId AND u.UserId=p.UserId AND u.IsDeleted=0 WHERE p.UserPermissionId=@id AND p.TenantId=@TenantId AND p.IsDeleted=0;";
    private const string OwnedScope = "SELECT COUNT(1) FROM IAM.UserScope WHERE UserScopeId=@id AND TenantId=@TenantId AND IsDeleted=0;";
    private const string OwnedRoleGrant = "SELECT COUNT(1) FROM IAM.RolePermission p JOIN IAM.Role r ON r.RoleId=p.RoleId AND r.TenantId=p.TenantId AND r.IsDeleted=0 AND r.IsSystemRole=0 WHERE p.RolePermissionId=@id AND p.TenantId=@TenantId AND p.IsDeleted=0 AND UPPER(LTRIM(RTRIM(r.RoleCode))) NOT IN (N'SYSTEM_ADMIN',N'TENANT_ADMIN');";

    private async Task<bool> CanEditBundleAsync(Guid id, CancellationToken ct)
        => await _roleBundleService.GetByIdAsync(id, ct) is { IsSystemBundle: false } bundle && bundle.TenantId == TenantId;

    // ── Permissions ───────────────────────────────────────────────────────────

    [HttpGet("permissions/{id:guid}")]
    public async Task<IActionResult> GetPermissionById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _permissionService.GetByIdAsync(id, cancellationToken);
        return item is not null && CanReadCatalogItem(item.TenantId) ? Ok(item) : NotFound();
    }

    [HttpGet("permissions")]
    public async Task<IActionResult> SearchPermissions([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] string? resourceCode, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => tenantId != Guid.Empty && tenantId == TenantId
            ? Ok(await _permissionService.SearchAsync(tenantId, searchTerm, resourceCode, pageNumber, pageSize, cancellationToken)) : Forbid();

    [HttpPost("permissions")]
    public async Task<IActionResult> CreatePermission([FromBody] CreatePermissionRequest request, CancellationToken cancellationToken)
    {
        if (!ManagePermissions || request.TenantId != TenantId || request.IsBuiltIn) return Forbid();
        if (string.IsNullOrWhiteSpace(request.PermissionCode) || request.PermissionCode.Contains(',')) return BadRequest("Enter a single permission code without commas.");
        request.CreatedByUserId = ActorId;
        var id = await _permissionService.CreateAsync(request, cancellationToken);
        return Ok(new { id });
    }

    [HttpPatch("permissions/{id:guid}/deactivate")]
    public async Task<IActionResult> DeactivatePermission(Guid id, [FromQuery] Guid? modifiedByUserId, CancellationToken cancellationToken)
    {
        if (!ManagePermissions) return Forbid();
        if (await _permissionService.GetByIdAsync(id, cancellationToken) is not { IsBuiltIn: false } permission || permission.TenantId != TenantId) return NotFound();
        await _permissionService.DeactivateAsync(id, ActorId, cancellationToken);
        return NoContent();
    }

    // ── Role Permissions ──────────────────────────────────────────────────────

    [HttpGet("permissions/{id:guid}/roles")]
    public async Task<IActionResult> GetPermissionRoles(Guid id, CancellationToken cancellationToken)
        => !ReadAccessConfiguration ? Forbid() : await CanUsePermissionAsync(id, cancellationToken)
            ? Ok((await _permissionService.GetByPermissionAsync(id, cancellationToken)).Where(grant => grant.TenantId == TenantId)) : NotFound();

    [HttpGet("matrix")]
    public async Task<IActionResult> GetMatrix([FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => ReadAccessConfiguration && tenantId == TenantId ? Ok(await _permissionService.GetMatrixAsync(tenantId, cancellationToken)) : Forbid();

    [HttpGet("permissions/{id:guid}/direct-users")]
    public async Task<IActionResult> GetPermissionDirectUsers(Guid id, CancellationToken cancellationToken)
        => !ManagePermissions ? Forbid() : await CanUsePermissionAsync(id, cancellationToken)
            ? Ok((await _userService.GetDirectUsersByPermissionAsync(id, cancellationToken)).Where(grant => grant.TenantId == TenantId)) : NotFound();

    [HttpGet("roles/{roleId:guid}/permissions")]
    public async Task<IActionResult> GetRolePermissions(Guid roleId, CancellationToken cancellationToken)
        => !ReadAccessConfiguration ? Forbid()
            : (await _roleService.GetByIdAsync(roleId, cancellationToken)) is { } role && CanReadCatalogItem(role.TenantId)
                ? Ok((await _permissionService.GetByRoleAsync(roleId, cancellationToken)).Where(grant => CanReadCatalogItem(grant.TenantId))) : NotFound();

    [HttpPost("role-permissions")]
    public async Task<IActionResult> AssignPermissionToRole([FromBody] AssignRolePermissionRequest request, CancellationToken cancellationToken)
    {
        if (!ManagePermissions || !ManageRoles || request.TenantId != TenantId) return Forbid();
        var role = await _roleService.GetByIdAsync(request.RoleId, cancellationToken);
        if (role is null || role.TenantId != TenantId || !role.IsActive || role.IsSystemRole || RolesController.IsReserved(role.RoleCode)
            || !await CanUsePermissionAsync(request.PermissionId, cancellationToken)) return NotFound();
        request.GrantedByUserId = ActorId;
        var id = await _permissionService.AssignToRoleAsync(request, cancellationToken);
        return id == Guid.Empty ? NotFound() : Ok(new { id });
    }

    [HttpDelete("role-permissions")]
    public async Task<IActionResult> RevokePermissionFromRole([FromBody] RevokeRolePermissionRequest request, CancellationToken cancellationToken)
    {
        if (!ManagePermissions || !ManageRoles) return Forbid();
        if (!await OwnsRecordAsync(OwnedRoleGrant, request.RolePermissionId, cancellationToken)) return NotFound();
        request.RevokedByUserId = ActorId;
        await _permissionService.RevokeFromRoleAsync(request, cancellationToken);
        return NoContent();
    }

    // ── User Roles ────────────────────────────────────────────────────────────

    [HttpGet("user-roles")]
    public async Task<IActionResult> SearchUserRoles([FromQuery] Guid tenantId, [FromQuery] Guid? userId, [FromQuery] Guid? roleId, [FromQuery] bool? isActive, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => tenantId != Guid.Empty && tenantId == TenantId && (ReadAccessConfiguration || (userId.HasValue && userId == ActorId))
            ? Ok(await _userRoleService.SearchAsync(tenantId, userId, roleId, isActive, pageNumber, pageSize, cancellationToken)) : Forbid();

    [HttpPost("user-roles")]
    public async Task<IActionResult> AssignRole([FromBody] AssignUserRoleRequest request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.CanManageRoles(User, request.TenantId)) return Forbid();
        var user = await _userService.GetByIdAsync(request.UserId, cancellationToken);
        if (user?.TenantId != request.TenantId) return NotFound();
        var role = await _roleService.GetByIdAsync(request.RoleId, cancellationToken);
        if (role is null || (role.TenantId != Guid.Empty && role.TenantId != request.TenantId) || !role.IsActive || RolesController.IsReserved(role.RoleCode)) return Forbid();
        request.AssignedByUserId = AuthenticatedRequestContext.GetUserId(User);
        request.ApproverId = null;
        var id = await _userRoleService.AssignAsync(request, cancellationToken);
        return Ok(new { id });
    }

    [HttpDelete("user-roles")]
    public async Task<IActionResult> RevokeUserRole([FromBody] RevokeUserRoleRequest request, CancellationToken cancellationToken)
    {
        if (!await CanChangeRoleAssignmentAsync(request.UserRoleId, cancellationToken)) return Forbid();
        request.RevokedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _userRoleService.RevokeAsync(request, cancellationToken);
        return NoContent();
    }

    [HttpDelete("user-roles/{id:guid}")]
    public async Task<IActionResult> RemoveRole(Guid id, [FromBody] RemoveRoleAssignmentRequest request, CancellationToken cancellationToken)
    {
        if (!await CanChangeRoleAssignmentAsync(id, cancellationToken)) return Forbid();
        request.UserRoleId = id;
        request.RemovedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _userRoleService.RemoveAsync(request, cancellationToken);
        return NoContent();
    }

    [HttpPatch("user-roles/{id:guid}/approve")]
    public async Task<IActionResult> ApproveRoleAssignment(Guid id, [FromBody] ApproveRoleAssignmentRequest request, CancellationToken cancellationToken)
    {
        if (!await CanChangeRoleAssignmentAsync(id, cancellationToken)) return Forbid();
        request.UserRoleId = id;
        request.ApprovedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _userRoleService.ApproveAsync(request, cancellationToken);
        return NoContent();
    }

    [HttpPatch("user-roles/{id:guid}/extend")]
    public async Task<IActionResult> ExtendRoleAssignment(Guid id, [FromBody] ExtendRoleAssignmentRequest request, CancellationToken cancellationToken)
    {
        if (!await CanChangeRoleAssignmentAsync(id, cancellationToken)) return Forbid();
        request.UserRoleId = id;
        request.ExtendedByUserId = AuthenticatedRequestContext.GetUserId(User);
        await _userRoleService.ExtendAsync(request, cancellationToken);
        return NoContent();
    }

    [HttpPatch("user-roles/{id:guid}/revoke")]
    public async Task<IActionResult> RevokeRoleAssignment(Guid id, [FromBody] RevokeUserRoleRequest request, CancellationToken cancellationToken)
    {
        request.UserRoleId = id;
        return await RevokeUserRole(request, cancellationToken);
    }

    private async Task<bool> CanChangeRoleAssignmentAsync(Guid id, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || !AuthenticatedRequestContext.CanManageRoles(User, tenantId)) return false;
        return await _userRoleService.CanManageAssignmentAsync(tenantId, id, cancellationToken);
    }

    [HttpGet("users/{userId:guid}/effective-permissions")]
    public async Task<IActionResult> GetEffectivePermissions(Guid userId, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId ||
            (AuthenticatedRequestContext.GetUserId(User) != userId && !AuthenticatedRequestContext.CanManageRoles(User, tenantId)
                && !AuthenticatedRequestContext.CanManagePermissions(User, tenantId))) return Forbid();
        if ((await _userService.GetByIdAsync(userId, cancellationToken))?.TenantId != tenantId) return NotFound();
        return Ok(await _userRoleService.GetEffectivePermissionsAsync(userId, cancellationToken));
    }

    // ── User Scopes ───────────────────────────────────────────────────────────

    [HttpGet("user-scopes")]
    public async Task<IActionResult> SearchUserScopes([FromQuery] Guid tenantId, [FromQuery] Guid? userId, [FromQuery] string? scopeTypeCode, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => tenantId != Guid.Empty && tenantId == TenantId && (ManagePermissions || (userId.HasValue && userId == ActorId))
            ? Ok(await _userScopeService.SearchAsync(tenantId, userId, scopeTypeCode, pageNumber, pageSize, cancellationToken)) : Forbid();

    [HttpGet("users/{userId:guid}/scopes")]
    public async Task<IActionResult> GetUserScopes(Guid userId, CancellationToken cancellationToken)
        => !CanReadSubject(userId) ? Forbid() : await OwnsUserAsync(userId, cancellationToken)
            ? Ok((await _userScopeService.GetByUserAsync(userId, cancellationToken)).Where(scope => scope.TenantId == TenantId)) : NotFound();

    [HttpPost("user-scopes")]
    public async Task<IActionResult> AssignUserScope([FromBody] AssignUserScopeRequest request, CancellationToken cancellationToken)
    {
        if (!ManagePermissions || request.TenantId != TenantId) return Forbid();
        if (!await OwnsUserAsync(request.UserId, cancellationToken)) return NotFound();
        request.GrantedByUserId = ActorId;
        var id = await _userScopeService.AssignAsync(request, cancellationToken);
        return id == Guid.Empty ? Conflict("The original access rule is no longer available. Refresh and try again.") : Ok(new { id });
    }

    [HttpDelete("user-scopes/{id:guid}")]
    public async Task<IActionResult> RevokeUserScope(Guid id, [FromQuery] Guid? revokedByUserId, CancellationToken cancellationToken)
    {
        if (!ManagePermissions) return Forbid();
        if (!await OwnsRecordAsync(OwnedScope, id, cancellationToken)) return NotFound();
        await _userScopeService.RevokeAsync(id, ActorId, cancellationToken);
        return NoContent();
    }

    // ── Security Policies ─────────────────────────────────────────────────────

    [HttpGet("security-policies/{id:guid}")]
    public async Task<IActionResult> GetSecurityPolicyById(Guid id, CancellationToken cancellationToken)
    {
        if (!ManagePermissions) return Forbid();
        var item = await _securityPolicyService.GetByIdAsync(id, cancellationToken);
        return item is not null && item.TenantId == TenantId ? Ok(item) : NotFound();
    }

    [HttpGet("security-policies")]
    public async Task<IActionResult> SearchSecurityPolicies([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] string? resourceCode, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => ManagePermissions && tenantId == TenantId
            ? Ok(await _securityPolicyService.SearchAsync(tenantId, searchTerm, resourceCode, pageNumber, pageSize, cancellationToken)) : Forbid();

    [HttpPost("security-policies")]
    public async Task<IActionResult> CreateSecurityPolicy([FromBody] CreateSecurityPolicyRequest request, CancellationToken cancellationToken)
    {
        if (!ManagePermissions || request.TenantId != TenantId) return Forbid();
        request.CreatedByUserId = ActorId;
        var id = await _securityPolicyService.CreateAsync(request, cancellationToken);
        return Ok(new { id });
    }

    [HttpPatch("security-policies/{id:guid}/deactivate")]
    public async Task<IActionResult> DeactivateSecurityPolicy(Guid id, [FromQuery] Guid? modifiedByUserId, CancellationToken cancellationToken)
    {
        if (!ManagePermissions) return Forbid();
        if ((await _securityPolicyService.GetByIdAsync(id, cancellationToken))?.TenantId != TenantId) return NotFound();
        await _securityPolicyService.DeactivateAsync(id, ActorId, cancellationToken);
        return NoContent();
    }

    // ── Role Bundles ──────────────────────────────────────────────────────────

    [HttpGet("role-bundles/{id:guid}")]
    public async Task<IActionResult> GetRoleBundleById(Guid id, CancellationToken cancellationToken)
    {
        if (!ManageRoles) return Forbid();
        var item = await _roleBundleService.GetByIdAsync(id, cancellationToken);
        return item is not null && item.TenantId == TenantId ? Ok(item) : NotFound();
    }

    [HttpGet("role-bundles")]
    public async Task<IActionResult> SearchRoleBundles([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => ManageRoles && tenantId == TenantId
            ? Ok(await _roleBundleService.SearchAsync(tenantId, searchTerm, pageNumber, pageSize, cancellationToken)) : Forbid();

    [HttpPost("role-bundles")]
    public async Task<IActionResult> CreateRoleBundle([FromBody] CreateRoleBundleRequest request, CancellationToken cancellationToken)
    {
        if (!ManageRoles || request.TenantId != TenantId || request.IsSystemBundle) return Forbid();
        request.CreatedByUserId = ActorId;
        var id = await _roleBundleService.CreateAsync(request, cancellationToken);
        return Ok(new { id });
    }

    [HttpPut("role-bundles/{id:guid}")]
    public async Task<IActionResult> UpdateRoleBundle(Guid id, [FromBody] UpdateRoleBundleRequest request, CancellationToken cancellationToken)
    {
        if (!ManageRoles) return Forbid();
        if (!await CanEditBundleAsync(id, cancellationToken)) return NotFound();
        request.BundleId = id;
        request.ModifiedByUserId = ActorId;
        await _roleBundleService.UpdateAsync(request, cancellationToken);
        return NoContent();
    }

    [HttpPatch("role-bundles/{id:guid}/activate")]
    public async Task<IActionResult> ActivateRoleBundle(Guid id, [FromQuery] Guid? modifiedByUserId, CancellationToken cancellationToken)
    {
        if (!ManageRoles) return Forbid();
        if (!await CanEditBundleAsync(id, cancellationToken)) return NotFound();
        await _roleBundleService.SetActiveAsync(id, true, ActorId, cancellationToken);
        return NoContent();
    }

    [HttpPatch("role-bundles/{id:guid}/deactivate")]
    public async Task<IActionResult> DeactivateRoleBundle(Guid id, [FromQuery] Guid? modifiedByUserId, CancellationToken cancellationToken)
    {
        if (!ManageRoles) return Forbid();
        if (!await CanEditBundleAsync(id, cancellationToken)) return NotFound();
        await _roleBundleService.SetActiveAsync(id, false, ActorId, cancellationToken);
        return NoContent();
    }

    [HttpGet("role-bundles/{id:guid}/roles")]
    public async Task<IActionResult> GetBundleRoles(Guid id, CancellationToken cancellationToken)
        => !ManageRoles ? Forbid() : (await _roleBundleService.GetByIdAsync(id, cancellationToken))?.TenantId == TenantId
            ? Ok(await _roleBundleService.GetRolesAsync(id, cancellationToken)) : NotFound();

    [HttpPut("role-bundles/{id:guid}/roles")]
    public async Task<IActionResult> SetBundleRoles(Guid id, [FromBody] SetBundleRolesRequest request, CancellationToken cancellationToken)
    {
        if (!ManageRoles) return Forbid();
        if (!await CanEditBundleAsync(id, cancellationToken)) return NotFound();
        foreach (var roleId in request.RoleIds.Distinct())
        {
            var role = await _roleService.GetByIdAsync(roleId, cancellationToken);
            if (role is null || (role.TenantId != TenantId && role.TenantId != Guid.Empty) || !role.IsActive || RolesController.IsReserved(role.RoleCode)) return BadRequest("Select active, assignable roles available to this tenant.");
        }
        request.BundleId = id;
        request.ModifiedByUserId = ActorId;
        await _roleBundleService.SetRolesAsync(request, cancellationToken);
        return NoContent();
    }

    [HttpPost("role-bundles/{id:guid}/assign-users")]
    public async Task<IActionResult> AssignBundleToUsers(Guid id, [FromBody] AssignBundleToUsersRequest request, CancellationToken cancellationToken)
    {
        if (!ManageRoles || request.TenantId != TenantId) return Forbid();
        if (await _roleBundleService.GetByIdAsync(id, cancellationToken) is not { IsSystemBundle: false, IsActive: true } bundle || bundle.TenantId != TenantId) return NotFound();
        foreach (var userId in request.UserIds.Distinct())
            if (!await OwnsUserAsync(userId, cancellationToken)) return NotFound();
        request.BundleId = id;
        request.AssignedByUserId = ActorId;
        await _roleBundleService.AssignToUsersAsync(request, cancellationToken);
        return NoContent();
    }

    // ── Permission Overrides ──────────────────────────────────────────────────

    [HttpGet("permission-overrides")]
    public async Task<IActionResult> SearchPermissionOverrides([FromQuery] Guid tenantId, [FromQuery] Guid? userId, [FromQuery] Guid? permissionId, [FromQuery] bool? isGranted, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
        => ManagePermissions && tenantId == TenantId
            ? Ok(await _userPermissionService.SearchAsync(tenantId, userId, permissionId, isGranted, searchTerm, pageNumber, pageSize, cancellationToken)) : Forbid();

    [HttpPost("permission-overrides")]
    public async Task<IActionResult> GrantPermissionOverride([FromBody] GrantUserPermissionRequest request, CancellationToken cancellationToken)
    {
        if (!ManagePermissions || request.TenantId != TenantId) return Forbid();
        if (!await OwnsUserAsync(request.UserId, cancellationToken) || !await CanUsePermissionAsync(request.PermissionId, cancellationToken)) return NotFound();
        request.GrantedByUserId = ActorId;
        request.ApprovedByUserId = null;
        var id = await _userPermissionService.GrantAsync(request, cancellationToken);
        return id == Guid.Empty ? NotFound() : Ok(new { id });
    }

    [HttpPut("permission-overrides/{id:guid}")]
    public async Task<IActionResult> UpdatePermissionOverride(Guid id, [FromBody] UpdateUserPermissionRequest request, CancellationToken cancellationToken)
    {
        if (!ManagePermissions) return Forbid();
        if (!await OwnsRecordAsync(OwnedOverride, id, cancellationToken)) return NotFound();
        request.UserPermissionId = id;
        request.ModifiedByUserId = ActorId;
        request.ApprovedByUserId = null;
        await _userPermissionService.UpdateAsync(request, cancellationToken);
        return NoContent();
    }

    [HttpDelete("permission-overrides/{id:guid}")]
    public async Task<IActionResult> RevokePermissionOverride(Guid id, [FromQuery] Guid? revokedByUserId, CancellationToken cancellationToken)
    {
        if (!ManagePermissions) return Forbid();
        if (!await OwnsRecordAsync(OwnedOverride, id, cancellationToken)) return NotFound();
        await _userPermissionService.RevokeAsync(id, ActorId, cancellationToken);
        return NoContent();
    }

    [HttpGet("permission-overrides/conflicts")]
    public async Task<IActionResult> ValidatePermissionConflicts([FromQuery] Guid tenantId, [FromQuery] Guid? userId, CancellationToken cancellationToken)
        => ManagePermissions && tenantId == TenantId ? Ok(await _userPermissionService.ValidateConflictsAsync(tenantId, userId, cancellationToken)) : Forbid();

    [HttpGet("permission-overrides/effective-scope")]
    public async Task<IActionResult> PreviewEffectiveScope([FromQuery] Guid tenantId, [FromQuery] Guid userId, CancellationToken cancellationToken)
        => !CanReadSubject(userId) || tenantId != TenantId ? Forbid() : await OwnsUserAsync(userId, cancellationToken)
            ? Ok(await _userPermissionService.PreviewEffectiveScopeAsync(tenantId, userId, cancellationToken)) : NotFound();

    [HttpGet("permission-overrides/{id:guid}/scopes")]
    public async Task<IActionResult> GetPermissionScopes(Guid id, CancellationToken cancellationToken)
        => !ManagePermissions ? Forbid() : await OwnsRecordAsync(OwnedOverride, id, cancellationToken)
            ? Ok(await _userPermissionService.GetScopesAsync(id, cancellationToken)) : NotFound();

    [HttpPost("permission-overrides/{id:guid}/scopes")]
    public async Task<IActionResult> AddPermissionScope(Guid id, [FromBody] AddPermissionScopeRequest request, CancellationToken cancellationToken)
    {
        if (!ManagePermissions) return Forbid();
        if (!await OwnsRecordAsync(OwnedOverride, id, cancellationToken)) return NotFound();
        request.UserPermissionId = id;
        request.CreatedByUserId = ActorId;
        var scopeId = await _userPermissionService.AddScopeAsync(request, cancellationToken);
        return Ok(new { id = scopeId });
    }

    [HttpDelete("permission-overrides/{id:guid}/scopes/{scopeId:guid}")]
    public async Task<IActionResult> RemovePermissionScope(Guid id, Guid scopeId, CancellationToken cancellationToken)
    {
        if (!ManagePermissions) return Forbid();
        return await _userPermissionService.RemoveScopeAsync(TenantId, id, scopeId, cancellationToken) ? NoContent() : NotFound();
    }
}
