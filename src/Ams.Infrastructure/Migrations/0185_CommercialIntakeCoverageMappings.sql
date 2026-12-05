SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;
BEGIN TRY
 DECLARE @Targets table(CoverageCode nvarchar(50),CoverageName nvarchar(300),LobCode nvarchar(50));
 INSERT @Targets VALUES
 (N'AUTO',N'Commercial Auto',N'COMM-AUTO'),
 (N'PROP',N'Commercial Property',N'COMM-PROP'),
 (N'UMB',N'Commercial Umbrella',N'COMM-UMB');
 DECLARE @Sources table(TenantId uniqueidentifier,TemplateId uniqueidentifier,CoverageName nvarchar(300),LobCode nvarchar(50),PRIMARY KEY(TenantId,TemplateId));
 INSERT @Sources
 SELECT t.TenantId,t.TemplateId,t.CoverageName,x.LobCode
 FROM Policy.PolicyCoverageDetailTemplate t WITH(UPDLOCK,HOLDLOCK)
 JOIN @Targets x ON x.CoverageCode=t.CoverageCode AND x.CoverageName=t.CoverageName
 WHERE t.IsActive=1 AND t.IsDeleted=0;
 IF EXISTS(SELECT 1 FROM @Sources GROUP BY TenantId,CoverageName HAVING COUNT(*)>1)
  THROW 51000,'Commercial coverage templates are ambiguous; verify configuration before mapping.',1;
 IF EXISTS(SELECT 1 FROM @Sources s JOIN Agency.LineOfBusiness l WITH(UPDLOCK,HOLDLOCK) ON l.TenantId=s.TenantId AND l.LobName=s.CoverageName GROUP BY s.TenantId,s.CoverageName HAVING COUNT(*)>1)
  THROW 51000,'Multiple commercial LOB records match a template name; verify configuration before mapping.',1;
 IF EXISTS(SELECT 1 FROM @Sources s JOIN Agency.LineOfBusiness l ON l.TenantId=s.TenantId AND l.LobName=s.CoverageName WHERE l.IsActive=0 OR l.IsDeleted=1)
  THROW 51000,'A matching commercial LOB is inactive or deleted; explicit configuration review is required.',1;
 IF EXISTS(SELECT 1 FROM @Sources s JOIN Agency.LineOfBusiness l WITH(UPDLOCK,HOLDLOCK) ON l.TenantId=s.TenantId AND l.LobCode=s.LobCode WHERE l.LobName<>s.CoverageName OR l.IsActive=0 OR l.IsDeleted=1)
  THROW 51000,'A commercial LOB code conflicts with existing configuration; no mappings were changed.',1;
 INSERT Agency.LineOfBusiness(TenantId,LobCode,LobName,Category,Description,IsActive,CreatedDateUtc,IsDeleted)
 SELECT s.TenantId,s.LobCode,s.CoverageName,N'Commercial',NULL,1,SYSUTCDATETIME(),0
 FROM @Sources s
 WHERE NOT EXISTS(SELECT 1 FROM Agency.LineOfBusiness l WITH(UPDLOCK,HOLDLOCK) WHERE l.TenantId=s.TenantId AND l.LobName=s.CoverageName);
 DECLARE @Mappings table(TenantId uniqueidentifier,TemplateId uniqueidentifier,LobId uniqueidentifier,PRIMARY KEY(TenantId,TemplateId));
 INSERT @Mappings
 SELECT s.TenantId,s.TemplateId,l.LobId FROM @Sources s
 JOIN Agency.LineOfBusiness l ON l.TenantId=s.TenantId AND l.LobName=s.CoverageName AND l.IsActive=1 AND l.IsDeleted=0;
 IF EXISTS(SELECT 1 FROM @Mappings m JOIN Submissions.IntakeCoverageDefinition d ON d.TenantId=m.TenantId AND d.TemplateId=m.TemplateId AND d.IsDeleted=0 WHERE d.LobId IS NOT NULL AND d.LobId<>m.LobId)
  THROW 51000,'An existing commercial intake mapping conflicts with the verified LOB; review it explicitly.',1;
 IF EXISTS(SELECT 1 FROM @Mappings m JOIN Submissions.IntakeCoverageDefinition d ON d.TenantId=m.TenantId AND d.TemplateId=m.TemplateId AND d.IsDeleted=0 WHERE d.IsActive=0)
  THROW 51000,'A commercial intake definition is disabled; explicit configuration review is required.',1;
 INSERT Submissions.IntakeCoverageDefinition(TenantId,TemplateId,LobId)
 SELECT m.TenantId,m.TemplateId,m.LobId FROM @Mappings m
 WHERE NOT EXISTS(SELECT 1 FROM Submissions.IntakeCoverageDefinition d WITH(UPDLOCK,HOLDLOCK) WHERE d.TenantId=m.TenantId AND d.TemplateId=m.TemplateId AND d.IsDeleted=0);
 UPDATE d SET LobId=m.LobId,ModifiedDateUtc=SYSUTCDATETIME()
 FROM Submissions.IntakeCoverageDefinition d JOIN @Mappings m ON m.TenantId=d.TenantId AND m.TemplateId=d.TemplateId
 WHERE d.IsDeleted=0 AND d.IsActive=1 AND d.LobId IS NULL;
 IF EXISTS(SELECT 1 FROM @Mappings m WHERE NOT EXISTS(SELECT 1 FROM Submissions.IntakeCoverageDefinition d WHERE d.TenantId=m.TenantId AND d.TemplateId=m.TemplateId AND d.LobId=m.LobId AND d.IsActive=1 AND d.IsDeleted=0))
  THROW 51000,'Commercial intake mapping verification failed.',1;
 COMMIT TRANSACTION;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;
