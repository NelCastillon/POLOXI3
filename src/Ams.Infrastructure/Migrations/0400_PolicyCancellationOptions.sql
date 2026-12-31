INSERT Policy.PolicyLifecycleOption
	(PolicyLifecycleOptionId,TenantId,OptionGroupCode,OptionCode,DisplayName,IsDefault,IsTerminal,IsPremiumBearing,RequiresDocument,IsActive,SortOrder,CreatedDateUtc,IsDeleted)
SELECT NEWID(),t.TenantId,v.GroupCode,v.Code,v.Code,v.IsDefault,0,0,0,1,v.SortOrder,SYSUTCDATETIME(),0
FROM Core.Tenant t
CROSS JOIN (VALUES
	(N'CancellationType',N'Flat',0,10), (N'CancellationType',N'Pro-Rata',1,20), (N'CancellationType',N'Short Rate',0,30),
	(N'CancellationPriority',N'Low',0,10), (N'CancellationPriority',N'Normal',1,20),
	(N'CancellationPriority',N'High',0,30), (N'CancellationPriority',N'Critical',0,40),
	(N'CancellationRequestType',N'Cancellation',1,10), (N'CancellationRequestType',N'Reinstatement',0,20)
) v(GroupCode,Code,IsDefault,SortOrder)
WHERE t.IsDeleted=0 AND NOT EXISTS (
	SELECT 1 FROM Policy.PolicyLifecycleOption o WHERE o.TenantId=t.TenantId AND o.OptionGroupCode=v.GroupCode AND o.OptionCode=v.Code
);
