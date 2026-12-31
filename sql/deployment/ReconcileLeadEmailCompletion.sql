SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME() <> N'AmsPoloxi' THROW 53437, 'AmsPoloxi only.', 1;
DECLARE @tenant uniqueidentifier='00000000-0000-0000-0000-000000000001',
		@lead uniqueidentifier='05CDF3CB-2BDA-4A8A-8D9F-D66CB450F64C', @now datetime2(7)=SYSUTCDATETIME();
DECLARE @targets TABLE (Id uniqueidentifier PRIMARY KEY);
INSERT @targets VALUES ('CCB2EC3D-90A6-4ADF-81D2-362E76C0DDAC'),('75ABEA2D-4883-4010-BF74-61F81D315133');
BEGIN TRANSACTION;
IF NOT EXISTS (SELECT 1 FROM CRM.Lead WITH (UPDLOCK,HOLDLOCK) WHERE TenantId=@tenant AND LeadId=@lead AND IsDeleted=0)
	THROW 53438, 'Lead changed. Review before reconciling.', 1;
IF (SELECT COUNT(*) FROM CRM.LeadActivity a WITH (UPDLOCK,HOLDLOCK) JOIN @targets t ON t.Id=a.ActivityId
	WHERE a.TenantId=@tenant AND a.LeadId=@lead AND a.IsDeleted=0 AND a.ActivityTypeCode='Email'
	  AND a.Subject LIKE 'Follow-up:%' AND a.OutcomeCode='Completed' AND a.ActivityDate<=@now
	  AND a.OpportunityId IS NULL AND (a.IsCompleted=1 OR (a.IsCompleted=0 AND a.ModifiedDateUtc IS NULL AND a.ModifiedByUserId IS NULL))
	  AND EXISTS (SELECT 1 FROM CRM.LeadEngagementOption o WHERE o.TenantId=a.TenantId AND o.OptionType='FollowUpStatus' AND o.Code=a.OutcomeCode AND o.IsActive=1 AND o.IsDeleted=0))<>2
	THROW 53439, 'Email evidence changed. Review before reconciling.', 1;
UPDATE a SET IsCompleted=1, ModifiedDateUtc=@now
FROM CRM.LeadActivity a JOIN @targets t ON t.Id=a.ActivityId
WHERE a.TenantId=@tenant AND a.LeadId=@lead AND a.IsCompleted=0;
DECLARE @changed int=@@ROWCOUNT;
IF @changed>0
BEGIN
	DECLARE @latest datetime2(3)=(SELECT MAX(ActivityDate) FROM CRM.LeadActivity WITH (HOLDLOCK) WHERE TenantId=@tenant AND LeadId=@lead AND IsDeleted=0 AND IsCompleted=1 AND ActivityDate<=@now);
	UPDATE CRM.Lead SET LastActivityDateUtc=@latest, ModifiedDateUtc=@now
	WHERE TenantId=@tenant AND LeadId=@lead AND (LastActivityDateUtc IS NULL OR LastActivityDateUtc<@latest);
END;
COMMIT;
SELECT @changed AS ReconciledEmails;
