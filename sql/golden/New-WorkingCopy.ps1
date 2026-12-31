$ErrorActionPreference='Stop'
$server='localhost\SQLEXPRESS'
& sqlcmd -S $server -E -C -I -b -d AmsPoloxi_Golden -i (Join-Path $PSScriptRoot 'Verify.sql')
if($LASTEXITCODE){throw 'Baseline verification failed'}
$sql=@'
SET NOCOUNT ON;
IF DB_ID(N'AmsPoloxi_Golden_Work') IS NOT NULL THROW 53100,'Working copy already exists. Never overwrite it.',1;
DECLARE @file nvarchar(4000)=CONVERT(nvarchar(3500),SERVERPROPERTY('InstanceDefaultBackupPath'))+N'\Golden_Work_'+CONVERT(nvarchar(36),NEWID())+N'.bak',
 @data nvarchar(4000)=CONVERT(nvarchar(3500),SERVERPROPERTY('InstanceDefaultDataPath'))+N'\AmsPoloxi_Golden_Work.mdf',
 @log nvarchar(4000)=CONVERT(nvarchar(3500),SERVERPROPERTY('InstanceDefaultLogPath'))+N'\AmsPoloxi_Golden_Work_log.ldf';
BACKUP DATABASE AmsPoloxi_Golden TO DISK=@file WITH COPY_ONLY,CHECKSUM;
RESTORE VERIFYONLY FROM DISK=@file WITH CHECKSUM;
RESTORE DATABASE AmsPoloxi_Golden_Work FROM DISK=@file WITH CHECKSUM, RECOVERY,
 MOVE 'AmsPoloxi_Golden' TO @data, MOVE 'AmsPoloxi_Golden_log' TO @log;
SELECT @file AS LocalBackup;
'@
& sqlcmd -S $server -E -C -I -b -d master -Q $sql
if($LASTEXITCODE){throw 'Copy failed'}
$verify=Get-Content -Raw (Join-Path $PSScriptRoot 'Verify.sql')
$verify.Replace("N'AmsPoloxi_Golden'", "N'AmsPoloxi_Golden_Work'") | & sqlcmd -S $server -E -C -I -b -d AmsPoloxi_Golden_Work
if($LASTEXITCODE){throw 'Working copy verification failed'}
