SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME() <> N'AmsPoloxi' THROW 53437, 'AmsPoloxi only.', 1;
BEGIN TRANSACTION;
DECLARE @now datetime2(7) = SYSUTCDATETIME();
UPDATE l SET LastActivityDateUtc = latest.ActivityDate
FROM CRM.Lead l
JOIN (
	SELECT TenantId, LeadId, CONVERT(datetime2(3), MAX(ActivityDate)) ActivityDate
	FROM CRM.LeadActivity WITH (HOLDLOCK)
	WHERE IsDeleted = 0 AND IsCompleted = 1 AND ActivityDate <= @now AND LeadId IS NOT NULL
	GROUP BY TenantId, LeadId
) latest ON latest.TenantId = l.TenantId AND latest.LeadId = l.LeadId
WHERE l.IsDeleted = 0 AND l.LastActivityDateUtc IS NULL;
SELECT @@ROWCOUNT AS FilledMissingDates;
COMMIT;
