SET XACT_ABORT ON;

INSERT IAM.Permission(PermissionId,PermissionCode,ModuleCode,PermissionActionId,PermissionName,IsActive,IsPrivileged,TenantId,ResourceCode,ActionCode,Description,IsBuiltIn,CreatedDateUtc,IsDeleted)
SELECT NEWID(),d.PermissionCode,v.ModuleCode,a.PermissionActionId,d.PermissionName,1,1,v.TenantId,d.ResourceCode,N'MANAGE',d.Description,1,SYSUTCDATETIME(),0
FROM (VALUES
	(N'BILLING_VIEW',N'BILLING_MANAGE',N'Manage billing settlements',N'Billing.Settlements',N'Allocate and reverse agency-bill cash, manage installment schedules, and reconcile billing statements.'),
	(N'COMMISSION_VIEW',N'COMMISSION_MANAGE',N'Manage commission reconciliation',N'Commissions.Reconciliation',N'Import and reconcile carrier statements, approve commission matches, and manage producer payables.')
)d(ViewCode,PermissionCode,PermissionName,ResourceCode,Description)
JOIN IAM.Permission v ON v.PermissionCode=d.ViewCode AND v.IsDeleted=0
CROSS APPLY(SELECT TOP(1) p.PermissionActionId FROM IAM.Permission p WHERE UPPER(p.ActionCode)=N'MANAGE' AND p.IsDeleted=0 AND p.IsActive=1 AND (p.TenantId=v.TenantId OR p.TenantId IS NULL) ORDER BY CASE WHEN p.TenantId=v.TenantId THEN 0 ELSE 1 END,p.PermissionCode)a
WHERE NOT EXISTS(SELECT 1 FROM IAM.Permission p WHERE p.PermissionCode=d.PermissionCode AND (p.TenantId=v.TenantId OR (p.TenantId IS NULL AND v.TenantId IS NULL)) AND p.IsDeleted=0);
