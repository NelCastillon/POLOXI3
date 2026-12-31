param(
	[ValidateSet('1.0.1')][string]$Version='1.0.1',
	[string]$SqlPackage='C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\Extensions\Microsoft\SQLDB\DAC\SqlPackage.exe'
)
$ErrorActionPreference='Stop'
$server='localhost\SQLEXPRESS'
$source='AmsPoloxi_Golden'
$out=Join-Path $PSScriptRoot "../../artifacts/database/$Version"
if((Test-Path $out) -and (Get-ChildItem -LiteralPath $out -Force)){throw 'Version exists. Never replace an existing release.'}
& sqlcmd -S $server -E -C -I -b -d $source -i (Join-Path $PSScriptRoot '../golden/Verify.sql')
if($LASTEXITCODE){throw 'Golden verification failed'}
& sqlcmd -S $server -E -C -I -b -d $source -i (Join-Path $PSScriptRoot 'Schema.sql')
if($LASTEXITCODE){throw 'Source schema is not reviewed for this release'}
$null=New-Item -ItemType Directory -Path $out -Force
$dac=Join-Path $out 'AgencyBinder.dacpac'
$parts=$Version.Split('.')
& $SqlPackage /Action:Extract "/SourceConnectionString:Server=$server;Database=$source;Integrated Security=True;TrustServerCertificate=True" "/TargetFile:$dac" "/p:DacMajorVersion=$($parts[0])" "/p:DacMinorVersion=$($parts[1])" /p:DacApplicationName=AgencyBinder /p:ExtractAllTableData=False /p:ExtractApplicationScopedObjectsOnly=True /p:IgnorePermissions=True /p:IgnoreUserLoginMappings=True /p:VerifyExtraction=False
if($LASTEXITCODE){throw 'Schema extraction failed; do not promote this directory.'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive=[IO.Compression.ZipFile]::OpenRead($dac)
try {
	if(!$archive.GetEntry('model.xml') -or ($archive.Entries | Where-Object FullName -Match '(^Data/|\.bcp$|\.sql$)')){throw 'Unexpected package payload'}
	$reader=[IO.StreamReader]::new($archive.GetEntry('model.xml').Open())
	try {$model=$reader.ReadToEnd()} finally {$reader.Dispose()}
	if(([regex]::Matches($model,'Type="SqlTable"')).Count -ne 983 -or $model -match 'GOLDEN-00[12]|@example\.invalid|Type="Sql(DatabaseScopedCredential|ExternalDataSource|User|Login)"'){throw 'Schema inventory or isolation check failed'}
} finally {$archive.Dispose()}
$files='Schema.sql','Ready.sql','Install.ps1','README.md'
foreach($file in $files){Copy-Item (Join-Path $PSScriptRoot $file) $out}
$hashes=[ordered]@{}
foreach($file in ($files+'AgencyBinder.dacpac')){$hashes[$file]=(Get-FileHash (Join-Path $out $file) -Algorithm SHA256).Hash}
[ordered]@{version=$Version;sqlMajor=16;compatibility=160;schemaThrough='0404_Ledger_Integrity';configurationIncluded=$false;sha256=$hashes} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $out 'manifest.json') -Encoding UTF8
Get-FileHash (Join-Path $out 'manifest.json') -Algorithm SHA256 | Format-List
