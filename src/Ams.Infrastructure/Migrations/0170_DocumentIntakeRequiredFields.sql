SET XACT_ABORT ON;

IF NOT EXISTS
(
	SELECT 1 FROM Core.ConfigurationSetting
	WHERE TenantId IS NULL AND ScopeCode = N'Platform'
	  AND SettingKey = N'DocumentIntake.Submission.RequiredFields' AND IsDeleted = 0
)
BEGIN
	INSERT Core.ConfigurationSetting
		(SettingId, TenantId, ScopeCode, SettingKey, SettingValue, DataTypeCode, DefaultValue,
		 Description, IsEncrypted, IsReadOnly, ModuleCode, CreatedDateUtc, IsDeleted)
	VALUES
		(NEWID(), NULL, N'Platform', N'DocumentIntake.Submission.RequiredFields', N'[]', N'Json', N'[]',
		 N'Additional reviewed fields required before Submission document intake promotion. JSON array of submission field paths, for example submission.requestedEffectiveDate. Mandatory Submission capture fields always apply. Managed separately from intake checklist questions.',
		 0, 0, N'DocumentIntake', SYSUTCDATETIME(), 0);
END;
