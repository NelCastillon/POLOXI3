param(
	[Parameter(Mandatory)][string]$Server,
	[Parameter(Mandatory)][ValidatePattern('^AgencyBinder_(Prod|Stage)_[A-Za-z0-9_]{1,64}$')][string]$Database,
	[switch]$LocalRehearsal,[string]$CandidateHash,
	[Parameter(Mandatory)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ManifestHash,
	[string]$Configuration,[string]$ApprovedConfigurationHash,[switch]$Install,
	[string]$SqlPackage='SqlPackage.exe'
)
$ErrorActionPreference='Stop'
if($LocalRehearsal){
	if($Server -cne 'localhost\SQLEXPRESS' -or $Database -cnotmatch '^AgencyBinder_Stage_[A-Za-z0-9_]+$' -or $ApprovedConfigurationHash){throw 'Rehearsal is local staging only'}
	$edition='4';$expected=$CandidateHash
}else{
	if($Database -cnotmatch '^AgencyBinder_Prod_[A-Za-z0-9_]+$' -or $CandidateHash){throw 'Production requires separate approval'}
	$edition='2,3';$expected=$ApprovedConfigurationHash
}
$manifest=Join-Path $PSScriptRoot 'manifest.json'
if((Get-FileHash $manifest).Hash -ne $ManifestHash){throw 'Unapproved manifest'}
$m=Get-Content $manifest -Raw | ConvertFrom-Json
foreach($name in 'Install.ps1','Schema.sql','Ready.sql','AgencyBinder.dacpac','README.md'){
	if((Get-FileHash (Join-Path $PSScriptRoot $name)).Hash -ne $m.sha256.$name){throw "File mismatch: $name"}
}
$cs=[System.Data.SqlClient.SqlConnectionStringBuilder]::new()
$cs['Data Source']=$Server
$cs['Initial Catalog']=$Database
$cs['Integrated Security']=$true
$cs['Encrypt']=$true
$cs['TrustServerCertificate']=[bool]$LocalRehearsal
$cn=[System.Data.SqlClient.SqlConnection]::new($cs.ConnectionString)
function Run([string]$text){
	$cmd=$cn.CreateCommand();$cmd.CommandTimeout=180;$cmd.CommandText=$text;$cmd.Transaction=$tx
	try {$null=$cmd.ExecuteNonQuery()} finally {$cmd.Dispose()}
}
$tx=$null
try {
	$cn.Open()
	Run @"
IF DB_NAME()<>N'$Database' OR CONVERT(int,SERVERPROPERTY('ProductMajorVersion'))<>16 OR CONVERT(int,SERVERPROPERTY('EngineEdition')) NOT IN ($edition)
 OR ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','VIEW DEFINITION'),0)<>1
 OR NOT EXISTS(SELECT 1 FROM sys.databases WHERE name=DB_NAME() AND compatibility_level=160 AND recovery_model_desc='FULL' AND page_verify_option_desc='CHECKSUM' AND is_trustworthy_on=0 AND is_db_chaining_on=0 AND is_read_only=0)
 OR EXISTS(SELECT 1 FROM sys.objects WHERE is_ms_shipped=0) OR EXISTS(SELECT 1 FROM sys.database_scoped_credentials)
 THROW 53200,'Require empty, secured SQL Server 2022 target with FULL recovery and CHECKSUM.',1;
"@
	if(!$Install){Write-Output 'Empty target preflight passed; no changes.';return}
	if(!$Configuration -or $expected -notmatch '^[0-9a-f]{64}$'){throw 'Configuration digest required'}
	$bytes=[IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Configuration).Path)
	$sha=[Security.Cryptography.SHA256]::Create()
	try {$digest=[BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')} finally {$sha.Dispose()}
	if($digest -ne $expected){throw 'Configuration digest mismatch'}
	$json=[Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xFEFF)
	if($json -match 'GOLDEN-00[12]|@example\.invalid'){throw 'Acceptance data forbidden'}
	$data=$json | ConvertFrom-Json
	$allowed='Master.Currency','Master.Country','Master.TimeZone','Master.StatusCategory','Master.StatusCode','Master.PermissionAction','Master.PaymentTerm','Master.CommissionPayeeType','Master.CommissionBasisType','Master.Industry','Core.Tenant','Core.Company','Core.Branch','Agency.LineOfBusiness','IAM.Permission','IAM.Role','Finance.ChartOfAccount','Finance.GLAccount','Accounting.PolicyAccountingOption','Billing.AgencyBillOption','Commission.CommissionAccountingOption','Submissions.SubmissionReferenceOption','Submissions.PolicyBindStatus','Submissions.PolicyCreationSource','Policy.PolicyLifecycleOption','Policy.CancellationReason','Policy.PolicyEndorsementOption','Renewal.AutomationSetting'
	if(!$data -or ($data.PSObject.Properties.Name | Where-Object {$_ -cnotin $allowed})){throw 'Unapproved table in configuration'}
	foreach($name in 'Master.Currency','Master.Country','Master.TimeZone','Master.StatusCategory','Master.StatusCode','Core.Tenant'){
		if(!$data.$name){throw "Missing configuration: $name"}
	}
	Run "EXEC sys.sp_addextendedproperty @name=N'AgencyBinder.Release',@value=N'Installing';"
	$dac=Join-Path $PSScriptRoot 'AgencyBinder.dacpac'
	& $SqlPackage /Action:Publish "/SourceFile:$dac" "/TargetConnectionString:$($cs.ConnectionString)" '/p:ExcludeObjectTypes=Users;Logins;RoleMembership;Permissions;DatabaseScopedCredentials;ExternalDataSources' /p:ScriptDatabaseOptions=False /p:BlockOnPossibleDataLoss=True /p:DropObjectsNotInSource=False /p:DropExtendedPropertiesNotInSource=False /p:IncludeTransactionalScripts=True
	if($LASTEXITCODE){throw 'Schema publish failed; quarantine target'}
	Run (Get-Content (Join-Path $PSScriptRoot 'Schema.sql') -Raw)
	$tx=$cn.BeginTransaction()
	Run "SET XACT_ABORT ON; IF EXISTS(SELECT 1 FROM sys.tables t JOIN sys.partitions p ON p.object_id=t.object_id WHERE p.index_id IN (0,1) AND p.rows>0) THROW 53201,'Unexpected seeded data.',1;"
	foreach($table in $allowed){
		if(!$data.$table){continue}
		$rows=@($data.$table)
		$columns=@($rows[0].PSObject.Properties.Name)
		if(!$columns.Count -or ($columns | Where-Object {$_ -notmatch '^[a-z][a-z0-9_]{0,127}$' -or $_ -match 'Secret|Token|Password|Credential|RowVersion|ByUserId'})){throw "Invalid columns for $table"}
		$names=($columns | ForEach-Object {"[$_]"}) -join ','
		$params=($columns | ForEach-Object {"@$_"}) -join ','
		Run "IF OBJECTPROPERTY(OBJECT_ID('$table'),'TableHasIdentity')=1 SET IDENTITY_INSERT $table ON;"
		foreach($row in $rows){
			if(Compare-Object $columns @($row.PSObject.Properties.Name)){throw "Inconsistent columns: $table"}
			$cmd=$cn.CreateCommand();$cmd.Transaction=$tx;$cmd.CommandText="INSERT INTO $table ($names) VALUES ($params);"
			try {
				foreach($col in $columns){
					$value=$row.$col
					if($null -eq $value){$value=[DBNull]::Value}
					$null=$cmd.Parameters.AddWithValue("@$col",$value)
				}
				$null=$cmd.ExecuteNonQuery()
			} finally {$cmd.Dispose()}
		}
		Run "IF OBJECTPROPERTY(OBJECT_ID('$table'),'TableHasIdentity')=1 SET IDENTITY_INSERT $table OFF;"
	}
	if($m.version -notmatch '^\d+\.\d+\.\d+$'){throw 'Invalid release version'}
	$release=if($LocalRehearsal){"Rehearsal-$($m.version)"}else{$m.version}
	Run "EXEC sys.sp_updateextendedproperty @name=N'AgencyBinder.Release',@value=N'$release'; EXEC sys.sp_addextendedproperty @name=N'AgencyBinder.ConfigurationSHA256',@value=N'$digest';"
	Run (Get-Content (Join-Path $PSScriptRoot 'Ready.sql') -Raw)
	$tx.Commit();$tx=$null
	Write-Output 'Configuration committed. Complete operational review before allowing traffic.'
} finally {
	if($tx -and $tx.Connection){$tx.Rollback()}
	$cn.Dispose()
}
