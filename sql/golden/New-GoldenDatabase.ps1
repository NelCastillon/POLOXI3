$ErrorActionPreference = 'Stop'
$server = 'localhost\SQLEXPRESS'
$target = 'AmsPoloxi_Golden'
$dac = 'C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\Extensions\Microsoft\SQLDB\DAC\SqlPackage.exe'
$package = Join-Path $PSScriptRoot ("schema-" + [guid]::NewGuid() + '.dacpac')
function Invoke-Check([string]$database, [string]$query) {
	& sqlcmd -S $server -E -C -b -I -d $database -Q $query
	if ($LASTEXITCODE) { throw 'Database safety check failed.' }
}
Invoke-Check AmsPoloxi "IF DB_ID('$target') IS NOT NULL THROW 53000,'Target exists. This script never replaces databases.',1; IF EXISTS(SELECT 1 FROM sys.synonyms) OR EXISTS(SELECT 1 FROM sys.sql_expression_dependencies WHERE referenced_database_name IS NOT NULL OR referenced_server_name IS NOT NULL) THROW 53001,'Check external references.',1;"
try {
	& $dac /Action:Extract "/SourceConnectionString:Server=$server;Database=AmsPoloxi;Integrated Security=True;TrustServerCertificate=True" "/TargetFile:$package" /p:ExtractAllTableData=False /p:ExtractApplicationScopedObjectsOnly=True /p:IgnorePermissions=True /p:IgnoreUserLoginMappings=True /p:VerifyExtraction=False
	if ($LASTEXITCODE) { throw 'Schema extraction failed.' }
	Invoke-Check master "CREATE DATABASE [$target]"
	& $dac /Action:Publish "/SourceFile:$package" "/TargetConnectionString:Server=$server;Database=$target;Integrated Security=True;TrustServerCertificate=True" '/p:ExcludeObjectTypes=Users;Logins;RoleMembership;Permissions;DatabaseScopedCredentials;ExternalDataSources' /p:ScriptDatabaseOptions=False /p:BlockOnPossibleDataLoss=True /p:DropObjectsNotInSource=False
	if ($LASTEXITCODE) { throw 'Schema publish failed.' }
	Invoke-Check $target "IF DB_NAME()<>N'$target' OR EXISTS(SELECT 1 FROM sys.tables t JOIN sys.partitions p ON p.object_id=t.object_id AND p.index_id IN(0,1) WHERE p.rows>0) OR (SELECT COUNT(*) FROM sys.tables)<>(SELECT COUNT(*) FROM AmsPoloxi.sys.tables) THROW 53002,'Expected empty matching schema.',1; SELECT COUNT(*) AS EmptyTables FROM sys.tables;"
} finally {
	if (Test-Path $package) { Remove-Item -LiteralPath $package }
}
