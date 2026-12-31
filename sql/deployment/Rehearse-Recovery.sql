SET NOCOUNT ON;
IF DB_NAME()<>'master' OR CONVERT(int,SERVERPROPERTY('EngineEdition'))<>4 OR CONVERT(int,SERVERPROPERTY('ProductMajorVersion'))<>16
 OR DB_ID('AgencyBinder_Stage_101_Restore') IS NOT NULL OR NOT EXISTS(SELECT 1 FROM AgencyBinder_Stage_101.sys.extended_properties WHERE class=0 AND name='AgencyBinder.Release' AND CONVERT(nvarchar(100),value)='Rehearsal-1.0.1')
 THROW 53401,'Requires isolated 1.0.1 rehearsal and unused restore target.',1;
DECLARE @start datetime2=SYSUTCDATETIME(),@base nvarchar(3500)=CONVERT(nvarchar(3200),SERVERPROPERTY('InstanceDefaultBackupPath'))+N'\AgencyBinder_Stage_101_'+CONVERT(nvarchar(36),NEWID());
DECLARE @full nvarchar(4000)=@base+'.bak',@log nvarchar(4000)=@base+'.trn',
 @mdf nvarchar(4000)=CONVERT(nvarchar(3400),SERVERPROPERTY('InstanceDefaultDataPath'))+N'\AgencyBinder_Stage_101_Restore.mdf',
 @ldf nvarchar(4000)=CONVERT(nvarchar(3400),SERVERPROPERTY('InstanceDefaultLogPath'))+N'\AgencyBinder_Stage_101_Restore_log.ldf';
BACKUP DATABASE AgencyBinder_Stage_101 TO DISK=@full WITH CHECKSUM;
BACKUP LOG AgencyBinder_Stage_101 TO DISK=@log WITH CHECKSUM;
RESTORE VERIFYONLY FROM DISK=@full WITH CHECKSUM;
RESTORE VERIFYONLY FROM DISK=@log WITH CHECKSUM;
DECLARE @restore datetime2=SYSUTCDATETIME();
RESTORE DATABASE AgencyBinder_Stage_101_Restore FROM DISK=@full WITH CHECKSUM,NORECOVERY,
 MOVE 'AgencyBinder_Stage_101' TO @mdf,MOVE 'AgencyBinder_Stage_101_log' TO @ldf;
RESTORE LOG AgencyBinder_Stage_101_Restore FROM DISK=@log WITH RECOVERY,CHECKSUM;
SELECT @full FullBackup,@log LogBackup,DATEDIFF_BIG(millisecond,@restore,SYSUTCDATETIME()) RestoreMilliseconds,DATEDIFF_BIG(millisecond,@start,SYSUTCDATETIME()) TotalMilliseconds;
GO
USE AgencyBinder_Stage_101_Restore;
GO
DBCC CHECKDB WITH NO_INFOMSGS,ALL_ERRORMSGS;
DBCC CHECKCONSTRAINTS WITH ALL_CONSTRAINTS,NO_INFOMSGS;
IF EXISTS(SELECT name,value FROM AgencyBinder_Stage_101.sys.extended_properties WHERE class=0 EXCEPT SELECT name,value FROM sys.extended_properties WHERE class=0)
 THROW 53402,'Release properties differ.',1;
DECLARE @sql nvarchar(max);
SELECT @sql=STRING_AGG(CONVERT(nvarchar(max),N'IF EXISTS(SELECT * FROM AgencyBinder_Stage_101.'+q.n+N' EXCEPT SELECT * FROM '+q.n+N') OR EXISTS(SELECT * FROM '+q.n+N' EXCEPT SELECT * FROM AgencyBinder_Stage_101.'+q.n+N') THROW 53403,''Restored data differs.'',1;'),CHAR(10))
FROM AgencyBinder_Stage_101.sys.tables t JOIN AgencyBinder_Stage_101.sys.schemas s ON s.schema_id=t.schema_id
CROSS APPLY(VALUES(QUOTENAME(s.name)+'.'+QUOTENAME(t.name))) q(n)
WHERE EXISTS(SELECT 1 FROM AgencyBinder_Stage_101.sys.partitions p WHERE p.object_id=t.object_id AND p.index_id IN(0,1) AND p.rows>0);
IF @sql IS NULL THROW 53404,'No configuration to compare.',1;
EXEC sys.sp_executesql @sql;
