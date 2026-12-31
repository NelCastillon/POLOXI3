SET NOCOUNT ON;
IF NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='AgencyBinder.Release' AND (
 (DB_NAME() LIKE 'AgencyBinder[_]Prod[_]%' AND CONVERT(nvarchar(128),value) IN ('1.0.0','1.0.1') AND CONVERT(int,SERVERPROPERTY('EngineEdition')) IN (2,3))
 OR (DB_NAME() LIKE 'AgencyBinder[_]Stage[_]%' AND CONVERT(nvarchar(128),value)='Rehearsal-1.0.1' AND CONVERT(int,SERVERPROPERTY('EngineEdition'))=4)))
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='AgencyBinder.ConfigurationSHA256' AND LEN(CONVERT(varchar(128),value))=64)
 THROW 53220,'A versioned production installation and approved configuration are required.',1;
IF EXISTS(SELECT 1 FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.partitions p ON p.object_id=t.object_id AND p.index_id IN(0,1)
 WHERE p.rows>0 AND s.name+'.'+t.name NOT IN (
 'Master.Currency','Master.Country','Master.TimeZone','Master.StatusCategory','Master.StatusCode','Master.PermissionAction','Master.PaymentTerm','Master.CommissionPayeeType','Master.CommissionBasisType','Master.Industry',
 'Core.Tenant','Core.Company','Core.Branch','Agency.LineOfBusiness','IAM.Permission','IAM.Role','Finance.ChartOfAccount','Finance.GLAccount','Accounting.PolicyAccountingOption','Billing.AgencyBillOption','Commission.CommissionAccountingOption',
 'Submissions.SubmissionReferenceOption','Submissions.PolicyBindStatus','Submissions.PolicyCreationSource','Policy.PolicyLifecycleOption','Policy.CancellationReason','Policy.PolicyEndorsementOption','Renewal.AutomationSetting'))
 THROW 53221,'Unexpected operational, identity, security grant or migration rows before handover.',1;
IF NOT EXISTS(SELECT 1 FROM Core.Tenant WHERE IsActive=1 AND IsDeleted=0)
 OR EXISTS(SELECT 1 FROM Core.Tenant t WHERE t.IsActive=1 AND t.IsDeleted=0 AND (
 NOT EXISTS(SELECT 1 FROM Master.Currency WHERE CurrencyCode=t.DefaultCurrencyCode AND IsActive=1)
 OR NOT EXISTS(SELECT 1 FROM Master.Country WHERE CountryCode=t.DefaultCountryCode AND IsActive=1)
 OR NOT EXISTS(SELECT 1 FROM Master.TimeZone WHERE TimeZoneId=t.DefaultTimeZoneId AND IsActive=1)
 OR NOT EXISTS(SELECT 1 FROM Core.Company c JOIN Core.Branch b ON b.CompanyId=c.CompanyId AND b.TenantId=c.TenantId WHERE c.TenantId=t.TenantId AND c.IsActive=1 AND b.IsActive=1 AND c.IsDeleted=0 AND b.IsDeleted=0)
 OR NOT EXISTS(SELECT 1 FROM Accounting.PolicyAccountingOption WHERE TenantId=t.TenantId AND IsActive=1 AND IsDeleted=0)
 OR NOT EXISTS(SELECT 1 FROM Commission.CommissionAccountingOption WHERE TenantId=t.TenantId AND IsActive=1 AND IsDeleted=0)
 OR (SELECT COUNT(*) FROM Billing.AgencyBillOption WHERE TenantId=t.TenantId AND OptionGroupCode='TrustAccount' AND IsActive=1 AND IsDeleted=0 AND IsDefault=1)<>1
 OR NOT EXISTS(SELECT 1 FROM Finance.ChartOfAccount WHERE TenantId=t.TenantId AND IsPostable=1 AND IsActive=1 AND IsDeleted=0)))
 THROW 53222,'Missing active tenant configuration or financial controls.',1;
IF EXISTS(SELECT 1 FROM Finance.ChartOfAccount a WHERE a.IsActive=1 AND a.IsDeleted=0 AND a.IsPostable=1 AND
 (SELECT COUNT(*) FROM Finance.GLAccount g WHERE g.TenantId=a.TenantId AND g.AccountCode=a.AccountCode AND g.IsActive=1 AND g.IsDeleted=0)<>1)
 OR EXISTS(SELECT 1 FROM Core.Branch b WHERE NOT EXISTS(SELECT 1 FROM Core.Company c WHERE c.TenantId=b.TenantId AND c.CompanyId=b.CompanyId))
 THROW 53223,'Invalid tenant ownership or ambiguous ledger mappings.',1;
