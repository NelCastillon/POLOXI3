INSERT INTO Platform.OperationalOption
	(OperationalOptionId, TenantId, OptionGroupCode, OptionCode, DisplayName, MetadataJson, SortOrder, IsDefault, IsActive, CreatedDateUtc, IsDeleted)
SELECT NEWID(), NULL, N'AcordFormStatus', source.StatusCode, source.StatusCode, N'{}', source.SortOrder, source.IsDefault, 1, SYSUTCDATETIME(), 0
FROM (VALUES
	(N'Blank', 10, 1),
	(N'Active', 20, 0),
	(N'In Progress', 30, 0),
	(N'Review', 40, 0),
	(N'Ready', 50, 0),
	(N'Pending E-Sign', 60, 0),
	(N'Issued', 70, 0),
	(N'Completed', 80, 0),
	(N'Archived', 90, 0)
) source(StatusCode, SortOrder, IsDefault)
WHERE NOT EXISTS (
	SELECT 1 FROM Platform.OperationalOption existing
	WHERE existing.TenantId IS NULL AND existing.OptionGroupCode=N'AcordFormStatus'
	  AND existing.OptionCode=source.StatusCode AND existing.IsDeleted=0
);
