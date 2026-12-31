SET XACT_ABORT ON;
SET NOCOUNT ON;
IF DB_NAME()<>N'AmsPoloxi' THROW 53430,'Review target before installing lead options.',1;
BEGIN TRANSACTION;
INSERT CRM.LeadEngagementOption(OptionId,TenantId,OptionType,Code,Label,SortOrder,IsActive,CreatedDateUtc,IsDeleted)
SELECT NEWID(),t.TenantId,v.Kind,v.Code,v.Code,v.SortOrder,1,SYSUTCDATETIME(),0
FROM Core.Tenant t CROSS JOIN (VALUES
 ('FollowUpStatus','Pending',10),('FollowUpStatus','Completed',20),('FollowUpStatus','Cancelled',30),
 ('AssignmentMethod','Round Robin',10),('AssignmentMethod','Least Loaded',20),('AssignmentMethod','Territory',30),('AssignmentMethod','Source',40),('AssignmentMethod','Producer',50),('AssignmentMethod','Team',60),('AssignmentMethod','Manual',70)
) v(Kind,Code,SortOrder)
WHERE t.IsActive=1 AND t.IsDeleted=0 AND NOT EXISTS(SELECT 1 FROM CRM.LeadEngagementOption x WITH(UPDLOCK,HOLDLOCK) WHERE x.TenantId=t.TenantId AND x.OptionType=v.Kind AND x.Code=v.Code);
SELECT @@ROWCOUNT AS AddedOptions;
COMMIT;
