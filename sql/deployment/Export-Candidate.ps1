param([Parameter(Mandatory)][guid]$TenantId,[Parameter(Mandatory)][string]$OutputFile)
$ErrorActionPreference='Stop'
$cn=[System.Data.SqlClient.SqlConnection]::new('Server=localhost\SQLEXPRESS;Database=AmsPoloxi_Golden;Integrated Security=True;Encrypt=True;TrustServerCertificate=True')
function Scalar([string]$sql){
	$cmd=$cn.CreateCommand();$cmd.CommandText=$sql
	$null=$cmd.Parameters.AddWithValue('@tenant',$TenantId)
	try {return $cmd.ExecuteScalar()} finally {$cmd.Dispose()}
}
$tables='Master.Currency','Master.Country','Master.TimeZone','Master.StatusCategory','Master.StatusCode','Master.PermissionAction','Master.PaymentTerm','Master.CommissionPayeeType','Master.CommissionBasisType','Master.Industry','Core.Tenant','Core.Company','Core.Branch','Agency.LineOfBusiness','IAM.Permission','IAM.Role','Finance.ChartOfAccount','Finance.GLAccount','Accounting.PolicyAccountingOption','Billing.AgencyBillOption','Commission.CommissionAccountingOption','Submissions.SubmissionReferenceOption','Submissions.PolicyBindStatus','Submissions.PolicyCreationSource','Policy.PolicyLifecycleOption'
try {
	$cn.Open()
	if(!(Scalar 'SELECT COUNT(*) FROM Core.Tenant t JOIN Core.Company c ON c.TenantId=t.TenantId JOIN Core.Branch b ON b.CompanyId=c.CompanyId AND b.TenantId=t.TenantId WHERE t.TenantId=@tenant AND t.IsActive=1 AND c.IsActive=1 AND b.IsActive=1 AND t.IsDeleted=0 AND c.IsDeleted=0 AND b.IsDeleted=0')){throw 'Incomplete tenant'}
	$parts=foreach($table in $tables){
		$columns=Scalar "SELECT STRING_AGG(CONVERT(nvarchar(max),QUOTENAME(name)),',') WITHIN GROUP(ORDER BY column_id) FROM sys.columns WHERE object_id=OBJECT_ID('$table') AND is_computed=0 AND system_type_id<>189 AND name NOT LIKE '%UserId' AND name NOT IN ('TaxId','PrimaryDomain','ActiveUsers','GoLiveDateUtc')"
		if(!$columns -or $columns -match 'secret|token|credential|password'){throw "Review $table columns"}
		$filter=if($columns.Contains('[TenantId]')){'WHERE (TenantId=@tenant OR TenantId IS NULL)'}else{''}
		$rows=Scalar "SELECT (SELECT $columns FROM $table $filter ORDER BY 1 FOR JSON PATH, INCLUDE_NULL_VALUES)"
		if($rows -and $rows -ne '[]'){'"'+$table+'":'+$rows}
	}
	$json='{'+($parts -join ',')+'}'
	if($json -match '@example\.invalid|GOLDEN-00[12]'){throw 'Acceptance records not allowed'}
	$file=[IO.File]::Open($OutputFile,'CreateNew','Write','None')
	try {$bytes=[Text.Encoding]::UTF8.GetBytes($json);$file.Write($bytes,0,$bytes.Length)}finally{$file.Dispose()}
	Get-FileHash $OutputFile | Format-List
} finally {$cn.Dispose()}
