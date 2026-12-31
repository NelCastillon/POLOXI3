INSERT INTO Platform.OperationalOption
	(OperationalOptionId, TenantId, OptionGroupCode, OptionCode, DisplayName, Description, MetadataJson, SortOrder, IsDefault, IsActive, CreatedDateUtc, IsDeleted)
SELECT NEWID(), NULL, source.GroupCode, source.Code, source.Label, NULL, N'{}', source.SortOrder, source.IsDefault, 1, SYSUTCDATETIME(), 0
FROM (VALUES
	(N'TaskStage', N'Intake', N'Intake', 10, 1),
	(N'TaskStage', N'In Progress', N'In Progress', 20, 0),
	(N'TaskStage', N'Review', N'Review', 30, 0),
	(N'TaskStage', N'Approval', N'Approval', 40, 0),
	(N'TaskStage', N'Done', N'Done', 50, 0),
	(N'TaskStatus', N'Open', N'Open', 10, 1),
	(N'TaskStatus', N'InProgress', N'In Progress', 20, 0),
	(N'TaskStatus', N'Blocked', N'Blocked', 30, 0),
	(N'TaskStatus', N'Completed', N'Completed', 40, 0),
	(N'TaskStatus', N'Closed', N'Closed', 50, 0),
	(N'TaskStatus', N'Cancelled', N'Cancelled', 60, 0)
) source(GroupCode, Code, Label, SortOrder, IsDefault)
WHERE NOT EXISTS (
	SELECT 1 FROM Platform.OperationalOption existing
	WHERE existing.TenantId IS NULL AND existing.OptionGroupCode = source.GroupCode
	  AND existing.OptionCode = source.Code AND existing.IsDeleted = 0
);
