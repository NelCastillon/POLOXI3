;WITH FieldTypes AS (
	SELECT t.TenantId, v.Code
	FROM Core.Tenant t
	CROSS JOIN (VALUES (N'Text'), (N'Number'), (N'Decimal'), (N'Currency'), (N'Percent'), (N'Date'), (N'Boolean'), (N'List')) v(Code)
	WHERE t.IsDeleted = 0
	UNION
	SELECT TenantId, TRIM(FieldValueTypeCode) FROM Policy.PolicyCoverageDetailTemplateField WHERE IsDeleted = 0
	UNION
	SELECT TenantId, TRIM(FieldValueTypeCode) FROM Policy.PolicyCoverageDetailField WHERE IsDeleted = 0
)
INSERT Policy.PolicyLifecycleOption
	(PolicyLifecycleOptionId, TenantId, OptionGroupCode, OptionCode, DisplayName, IsDefault, IsTerminal,
	 IsPremiumBearing, RequiresDocument, IsActive, SortOrder, CreatedDateUtc, IsDeleted)
SELECT NEWID(), f.TenantId, N'CoverageFieldValueType', f.Code, f.Code,
	   CASE WHEN f.Code = N'Text' AND NOT EXISTS (
		   SELECT 1 FROM Policy.PolicyLifecycleOption d WHERE d.TenantId = f.TenantId
		   AND d.OptionGroupCode = N'CoverageFieldValueType' AND d.IsDefault = 1 AND d.IsDeleted = 0
	   ) THEN 1 ELSE 0 END, 0, 0, 0, 1, 10, SYSUTCDATETIME(), 0
FROM FieldTypes f
JOIN Core.Tenant t ON t.TenantId = f.TenantId AND t.IsDeleted = 0
WHERE f.Code <> N'' AND NOT EXISTS (
	SELECT 1 FROM Policy.PolicyLifecycleOption o WHERE o.TenantId = f.TenantId
	AND o.OptionGroupCode = N'CoverageFieldValueType' AND o.OptionCode = f.Code
);
