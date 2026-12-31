$ErrorActionPreference='Stop'
$root=(Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$out=Join-Path $root ('artifacts/application/'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')+'Z')
if(Test-Path $out){throw 'Release directory exists.'}
$null=New-Item -ItemType Directory -Path $out -Force
$hashes=[ordered]@{}
foreach($project in 'src/Ams.Api','src/Ams.Web','Ams.Worker'){
	$name=Split-Path $project -Leaf
	$dest=Join-Path $out $name
	& dotnet publish (Join-Path $root "$project/$name.csproj") -c Release --no-build --no-restore -o $dest --tl:off
	if($LASTEXITCODE){throw "Publish failed: $name"}
	foreach($suffix in '.dll','.deps.json','.runtimeconfig.json'){
		if(!(Test-Path (Join-Path $dest ($name+$suffix)) -PathType Leaf)){throw "Missing $name$suffix"}
	}
	$built=Join-Path $root "$project/bin/Release/net10.0/$name.dll"
	if((Get-FileHash $built).Hash -ne (Get-FileHash (Join-Path $dest "$name.dll")).Hash){throw "Published binary differs: $name"}
	foreach($file in Get-ChildItem -LiteralPath $dest -Recurse -Force -File){
		if($file.Name -match '^(appsettings.*\.json|settings\.job|\.env.*|secrets\.json)(\.(br|gz))?$|\.(pfx|p12|key|pem|bak|mdf|ldf|log|user|publishsettings)$'){
			Remove-Item -LiteralPath $file.FullName -Force
			continue
		}
		$relative=$file.FullName.Substring($out.Length+1).Replace('\','/')
		$hashes[$relative]=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
	}
}
[ordered]@{configuration='Release';framework='net10.0';stagedOnly=$true;environmentSettingsIncluded=$false;providerActivationApproved=$false;sha256=$hashes} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $out 'manifest.json') -Encoding UTF8
Write-Output "Staged $($hashes.Count) files at $out"
