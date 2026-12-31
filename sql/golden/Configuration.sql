SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME()<>N'AmsPoloxi_Golden' OR @@TRANCOUNT<>1 THROW 53004,'Empty Golden target and caller transaction required.',1;
IF EXISTS(SELECT 1 FROM sys.tables t JOIN sys.partitions p ON t.object_id=p.object_id AND p.index_id IN(0,1) WHERE p.rows>0) THROW 53005,'Refusing to overwrite existing data.',1;
DECLARE @tenant uniqueidentifier='00000000-0000-0000-0000-000000000001';
-- Explicit allowlist. Order follows parent dependencies. No operational, security material or integration tables.
DECLARE @copy TABLE(seq int IDENTITY,objectName sysname,filter nvarchar(500));
INSERT @copy(objectName,filter) VALUES
('Master.Currency',NULL),('Master.Country',NULL),('Master.TimeZone',NULL),('Master.StatusCategory',NULL),('Master.StatusCode',NULL),('Master.PermissionAction',NULL),('Master.CommissionPayeeType',NULL),('Master.CommissionBasisType',NULL),('Master.Industry',NULL),('Master.PaymentTerm',NULL),
('Core.Tenant',N'IsActive=1 AND IsDeleted=0'),('Core.Company',N'TenantId=@tenant AND IsDeleted=0'),('Core.Branch',N'TenantId=@tenant AND IsDeleted=0'),
('IAM.Role',N'IsDeleted=0 AND (TenantId IS NULL OR TenantId IN (SELECT TenantId FROM Core.Tenant))'),('IAM.Permission',N'IsDeleted=0 AND (TenantId IS NULL OR TenantId IN (SELECT TenantId FROM Core.Tenant))'),
('IAM.RolePermission',N'IsDeleted=0 AND RoleId IN (SELECT RoleId FROM IAM.Role) AND PermissionId IN (SELECT PermissionId FROM IAM.Permission) AND (TenantId IS NULL OR TenantId IN (SELECT TenantId FROM Core.Tenant))'),
('Agency.Carrier',N'TenantId=@tenant AND IsDeleted=0 AND IsActive=1'),('Core.Carrier',N'TenantId=@tenant AND IsDeleted=0 AND IsActive=1'),('Agency.LineOfBusiness',N'TenantId=@tenant AND IsDeleted=0 AND IsActive=1'),
('CRM.OpportunityStage',N'TenantId=@tenant AND IsActive=1'),('Finance.ChartOfAccount',N'TenantId=@tenant AND IsDeleted=0'),('Finance.GLAccount',N'TenantId=@tenant AND IsDeleted=0'),
('Accounting.PolicyAccountingOption',N'TenantId=@tenant AND IsDeleted=0'),('Billing.AgencyBillOption',N'TenantId=@tenant AND IsDeleted=0'),('Commission.CommissionAccountingOption',N'TenantId=@tenant AND IsDeleted=0'),('Commission.CommissionPlan',N'TenantId=@tenant AND IsDeleted=0'),('Submissions.SubmissionReferenceOption',N'TenantId=@tenant AND IsDeleted=0'),('Policy.PolicyLifecycleOption',N'TenantId=@tenant AND IsDeleted=0');
INSERT @copy(objectName,filter) VALUES ('Submissions.PolicyBindStatus',N'TenantId=@tenant AND IsDeleted=0'),('Submissions.PolicyCreationSource',N'TenantId=@tenant AND IsDeleted=0');
DECLARE @name sysname,@filter nvarchar(500),@columns nvarchar(max),@query nvarchar(max),@identity bit;
DECLARE config CURSOR LOCAL FAST_FORWARD FOR SELECT objectName,filter FROM @copy ORDER BY seq;
OPEN config; FETCH NEXT FROM config INTO @name,@filter;
WHILE @@FETCH_STATUS=0
BEGIN
 SELECT @columns=STRING_AGG(CONVERT(nvarchar(max),QUOTENAME(name)),',') WITHIN GROUP(ORDER BY column_id),@identity=MAX(CONVERT(int,is_identity))
 FROM sys.columns WHERE object_id=OBJECT_ID(@name) AND is_computed=0 AND system_type_id<>189 AND name NOT IN ('TaxId','PrimaryDomain','ActiveUsers','CreatedByUserId','ModifiedByUserId','DeletedByUserId','GrantedByUserId','GoLiveDateUtc');
 IF @columns IS NULL OR @columns LIKE '%password%' OR @columns LIKE '%secret%' OR @columns LIKE '%token%' OR @columns LIKE '%credential%' THROW 53006,'Check allowlist schema.',1;
 SET @query=IIF(@identity=1,N'SET IDENTITY_INSERT '+@name+' ON; ',N'')+N'INSERT '+@name+'('+@columns+') SELECT '+@columns+' FROM AmsPoloxi.'+@name+COALESCE(N' WHERE '+@filter,N'')+N';'+IIF(@identity=1,N'SET IDENTITY_INSERT '+@name+' OFF;',N'');
 EXEC sys.sp_executesql @query,N'@tenant uniqueidentifier',@tenant;
 FETCH NEXT FROM config INTO @name,@filter;
END;
CLOSE config; DEALLOCATE config;
INSERT IAM.[User](UserId,TenantId,UserTypeCode,UserName,Email,FirstName,LastName,IsActive,IsLocked,IsLockedOut,IsDeleted,IsProducer)
SELECT u.UserId,u.TenantId,u.UserTypeCode,CONCAT('test-',CONVERT(char(36),u.UserId)),CONCAT(CONVERT(char(36),u.UserId),'@example.invalid'),'Golden',LEFT(CONVERT(char(36),u.UserId),8),0,1,1,0,u.IsProducer
FROM AmsPoloxi.IAM.[User] u JOIN Core.Tenant t ON t.TenantId=u.TenantId WHERE u.IsDeleted=0 AND u.IsActive=1;
INSERT IAM.UserRole(UserRoleId,UserId,RoleId,TenantId,IsActive,IsDeleted,EffectiveStartDateUtc,EffectiveEndDateUtc,ScopeTypeCode,ScopeValue)
SELECT m.UserRoleId,u.UserId,r.RoleId,u.TenantId,m.IsActive,0,m.EffectiveStartDateUtc,m.EffectiveEndDateUtc,m.ScopeTypeCode,m.ScopeValue
FROM AmsPoloxi.IAM.UserRole m JOIN IAM.[User] u ON u.UserId=m.UserId AND (m.TenantId IS NULL OR m.TenantId=u.TenantId) JOIN IAM.Role r ON r.RoleId=m.RoleId AND (r.TenantId IS NULL OR r.TenantId=u.TenantId) WHERE m.IsDeleted=0 AND m.IsActive=1;
INSERT Commission.CommissionPayee(CommissionPayeeId,TenantId,UserId,PayeeCode,PayeeName,CommissionPayeeTypeId,CurrencyCode,IsActive,CommissionPlanId,PayeeTypeCode,SplitPercentage,EffectiveDate,StatusCode,PayeeId)
SELECT p.CommissionPayeeId,p.TenantId,p.UserId,p.PayeeCode,u.UserName,p.CommissionPayeeTypeId,p.CurrencyCode,1,p.CommissionPlanId,p.PayeeTypeCode,p.SplitPercentage,p.EffectiveDate,p.StatusCode,p.PayeeId FROM AmsPoloxi.Commission.CommissionPayee p JOIN IAM.[User] u ON u.UserId=p.UserId AND u.TenantId=p.TenantId JOIN Commission.CommissionPlan cp ON cp.CommissionPlanId=p.CommissionPlanId AND cp.TenantId=p.TenantId WHERE p.IsDeleted=0 AND p.IsActive=1;
INSERT Commission.CommissionSplitRule(SplitRuleId,TenantId,CommissionPlanId,RuleName,SplitTypeCode,PayeeId,SplitPct,OverrideRatePct,Priority,EffectiveStartDate,EffectiveEndDate,StatusCode)
SELECT s.SplitRuleId,s.TenantId,s.CommissionPlanId,s.RuleName,s.SplitTypeCode,s.PayeeId,s.SplitPct,s.OverrideRatePct,s.Priority,s.EffectiveStartDate,s.EffectiveEndDate,s.StatusCode FROM AmsPoloxi.Commission.CommissionSplitRule s JOIN Commission.CommissionPayee p ON p.TenantId=s.TenantId AND p.PayeeId=s.PayeeId AND p.CommissionPlanId=s.CommissionPlanId WHERE s.IsDeleted=0 AND s.StatusCode='Active';
IF EXISTS(SELECT 1 FROM IAM.[User] WHERE IsActive=1 OR PasswordHash IS NOT NULL OR PasswordSalt IS NOT NULL) THROW 53007,'Unexpected identity material.',1;
IF (SELECT COUNT(*) FROM Core.Tenant)<2 THROW 53008,'Isolation tenant missing.',1;
