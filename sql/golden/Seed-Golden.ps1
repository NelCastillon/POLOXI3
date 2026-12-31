param([switch]$Commit)
$ErrorActionPreference = 'Stop'
$repo = Get-Content -Raw (Join-Path $PSScriptRoot '../../src/Ams.Infrastructure/Persistence/Repositories/PolicyAccountingRepository.cs')
$sql = [regex]::Match($repo,'(?s)public async Task ProcessPolicyCreatedEventAsync\(.*?const string sql = """(.*?)""";').Groups[1].Value
if (!$sql -or $sql -notmatch 'Finance.JournalControl' -or $sql -match '(?i)\bUSE\s|AmsPoloxi\.|\bEXEC(?:UTE)?\s|\bROLLBACK\b' -or ([regex]::Matches($sql,'(?i)\bBEGIN TRAN(?:SACTION)?\b')).Count -ne 1) { throw 'Review changed accounting SQL before running.' }
$c = New-Object System.Data.SqlClient.SqlConnection 'Server=localhost\SQLEXPRESS;Database=AmsPoloxi_Golden;Integrated Security=True;TrustServerCertificate=True;Application Name=GoldenFixture'
try {
	$c.Open()
	if ($c.Database -cne 'AmsPoloxi_Golden') { throw 'Wrong database' }
	$tx=$c.BeginTransaction()
	$q=$c.CreateCommand(); $q.Transaction=$tx; $q.CommandTimeout=120
	$q.CommandText='SET ARITHABORT ON;SET QUOTED_IDENTIFIER ON;SET LOCK_TIMEOUT 10000;'
	[void]$q.ExecuteNonQuery()
	foreach($part in 'Configuration','Policies') {
		$q.CommandText=Get-Content -Raw (Join-Path $PSScriptRoot "$part.sql")
		[void]$q.ExecuteNonQuery()
		Write-Output "$part staged"
	}
	$q.CommandText="SELECT TenantId,PolicyCreatedEventId FROM Accounting.PolicyCreatedEvent WHERE StatusCode='Processing' ORDER BY PolicyCreatedEventId"
	$events=New-Object System.Data.DataTable; $events.Load($q.ExecuteReader())
	if($events.Rows.Count -ne 2){throw 'Expected two events'}
	foreach($event in $events.Rows){
		$q.Parameters.Clear()
		[void]$q.Parameters.AddWithValue('@TenantId',$event.TenantId)
		[void]$q.Parameters.AddWithValue('@EventId',$event.PolicyCreatedEventId)
		$q.CommandText=$sql
		[void]$q.ExecuteNonQuery()
		[void]$q.ExecuteNonQuery()
		$q.CommandText="IF @@TRANCOUNT<>1 THROW 53020,'Expected outer fixture transaction.',1; UPDATE Accounting.PolicyCreatedEvent SET StatusCode='Completed',ProcessedDateUtc=SYSUTCDATETIME(),ModifiedDateUtc=SYSUTCDATETIME() WHERE TenantId=@TenantId AND PolicyCreatedEventId=@EventId AND StatusCode='Processing'; IF @@ROWCOUNT<>1 THROW 53021,'Event claim changed.',1;"
		[void]$q.ExecuteNonQuery()
	}
	$q.Parameters.Clear()
	$q.CommandText="DECLARE @tenant uniqueidentifier,@actor uniqueidentifier; SELECT TOP(1) @tenant=TenantId,@actor=CreatedByUserId FROM Accounting.PolicyCreatedEvent WHERE StatusCode='Completed' ORDER BY PolicyCreatedEventId; IF @actor IS NULL THROW 53022,'Missing fixture actor.',1; EXEC Finance.CaptureTrialBalance @TenantId=@tenant,@UserId=@actor;"
	[void]$q.ExecuteNonQuery()
	$q.CommandText=Get-Content -Raw (Join-Path $PSScriptRoot 'Verify.sql')
	[void]$q.ExecuteNonQuery()
	if($Commit){$tx.Commit();'Golden baseline committed'}else{'All checks passed; rolling back'}
} finally {
	if ($tx -and $tx.Connection) { $tx.Rollback() }
	$c.Dispose()
}
