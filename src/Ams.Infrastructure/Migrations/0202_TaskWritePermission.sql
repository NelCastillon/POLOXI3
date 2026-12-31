SET XACT_ABORT ON;

;WITH PermissionScopes AS (
	SELECT TenantId FROM IAM.Permission WHERE PermissionCode = N'TASK_VIEW' AND IsDeleted = 0
	UNION
	SELECT TenantId FROM IAM.Role WHERE RoleCode IN (N'CSR', N'SERVICE_MANAGER', N'OPERATIONS') AND IsBuiltIn = 1 AND IsDeleted = 0
)
INSERT IAM.Permission (PermissionId, TenantId, PermissionCode, PermissionName, ResourceCode, ActionCode, PermissionActionId, ModuleCode, Description, IsBuiltIn, IsActive, CreatedDateUtc, IsDeleted)
SELECT NEWID(), s.TenantId, N'TASK_MANAGE', N'Manage tasks', N'Tasks', N'MANAGE', a.PermissionActionId, N'Operations', N'Create, edit, assign, complete, reopen, and remove tasks.', 1, 1, SYSUTCDATETIME(), 0
FROM PermissionScopes s
CROSS APPLY (
	SELECT TOP (1) p.PermissionActionId FROM IAM.Permission p
	WHERE p.ActionCode = N'MANAGE' AND p.IsDeleted = 0 AND p.IsActive = 1 AND (p.TenantId = s.TenantId OR p.TenantId IS NULL)
	ORDER BY CASE WHEN p.TenantId = s.TenantId THEN 0 ELSE 1 END, p.PermissionId
) a
WHERE NOT EXISTS (
	SELECT 1 FROM IAM.Permission p WHERE p.PermissionCode = N'TASK_MANAGE' AND p.IsDeleted = 0
	  AND (p.TenantId = s.TenantId OR (p.TenantId IS NULL AND s.TenantId IS NULL))
);

INSERT IAM.RolePermission (RolePermissionId, TenantId, RoleId, PermissionId, PermissionCode, GrantedDateUtc, CreatedDateUtc, IsDeleted)
SELECT NEWID(), r.TenantId, r.RoleId, p.PermissionId, N'TASK_MANAGE', SYSUTCDATETIME(), SYSUTCDATETIME(), 0
FROM IAM.Role r
CROSS APPLY (
	SELECT TOP (1) PermissionId FROM IAM.Permission
	WHERE PermissionCode = N'TASK_MANAGE' AND IsDeleted = 0 AND (TenantId = r.TenantId OR TenantId IS NULL)
	ORDER BY CASE WHEN TenantId = r.TenantId THEN 0 ELSE 1 END, PermissionId
) p
WHERE r.RoleCode IN (N'CSR', N'SERVICE_MANAGER', N'OPERATIONS') AND r.IsBuiltIn = 1 AND r.IsDeleted = 0
  AND NOT EXISTS (
	  SELECT 1 FROM IAM.RolePermission g WHERE g.RoleId = r.RoleId AND g.PermissionCode = N'TASK_MANAGE'
		AND (g.TenantId = r.TenantId OR g.TenantId IS NULL)
  );
