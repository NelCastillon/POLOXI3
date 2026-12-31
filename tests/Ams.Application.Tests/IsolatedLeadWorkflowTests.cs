using System.Data;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.Carriers;
using Ams.Application.Features.Duplicates;
using Ams.Application.Features.LeadActivities;
using Ams.Application.Features.Leads;
using Ams.Infrastructure.Persistence.Repositories;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Ams.Application.Tests;

public sealed class IsolatedLeadWorkflowTests
{
    private sealed class LocalCopyFactAttribute : FactAttribute
    {
        public LocalCopyFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("AMS_RUN_LOCAL_LEAD_COPY") != "1")
                Skip = "Requires explicit opt-in to disposable local SQL Express backup/restore.";
        }
    }

    private sealed class CopyFactory(string database) : ISqlConnectionFactory
    {
        public async Task<IDbConnection> CreateOpenConnectionAsync(CancellationToken cancellationToken = default)
        {
            var connection = new SqlConnection(Local + ";Initial Catalog=" + database);
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
    }

    private const string Local = @"Server=localhost\SQLEXPRESS;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Pooling=false";

    [LocalCopyFact]
    public async Task MergeThenConvert_PreservesActivityAndCreatesOneLinkedDraft()
        => await WithCopyAsync(ExerciseAsync);

    [LocalCopyFact]
    public async Task SubmissionRegisters_MatchActiveTenantRecords()
        => await WithCopyAsync(async (factory, db) =>
        {
            var repo = new SubmissionRepository(factory);
            var tenants = await db.QueryAsync<Guid>("SELECT TenantId FROM Submissions.Submission WHERE IsDeleted=0 UNION SELECT TenantId FROM Submissions.BoundPolicy WHERE IsDeleted=0");
            Assert.NotEmpty(tenants);
            foreach (var tenant in tenants)
            {
                var expected = (await db.QueryAsync<(Guid Id, int Markets, int Quotes)>("""
                    SELECT s.SubmissionId,
                        (SELECT COUNT(*) FROM Submissions.SubmissionMarket m WHERE m.SubmissionId=s.SubmissionId AND m.TenantId=s.TenantId AND m.IsDeleted=0),
                        (SELECT COUNT(*) FROM Submissions.Quote q WHERE q.SubmissionId=s.SubmissionId AND q.IsDeleted=0)
                    FROM Submissions.Submission s WHERE s.TenantId=@tenant AND s.IsDeleted=0
                    """, new { tenant })).ToDictionary(x => x.Id);
                var seen = new HashSet<Guid>();
                const int size = 7;
                for (int page = 1; page <= 1 + expected.Count / size; page++)
                {
                    var result = await repo.SearchAsync(tenant, null, null, null, page, size);
                    Assert.Equal(expected.Count, result.TotalCount);
                    foreach (var row in result.Items)
                    {
                        Assert.True(seen.Add(row.SubmissionId));
                        Assert.Equal(tenant, row.TenantId);
                        var counts = expected[row.SubmissionId];
                        Assert.Equal(counts.Markets, row.MarketCount);
                        Assert.Equal(counts.Quotes, row.QuoteCount);
                    }
                }
                Assert.Equal(expected.Count, seen.Count);
                const string quoteSql = "SELECT q.QuoteId FROM Submissions.Quote q JOIN Submissions.Submission s ON s.SubmissionId=q.SubmissionId WHERE s.TenantId=@tenant AND s.IsDeleted=0 AND q.IsDeleted=0";
                var quotes = await db.QueryAsync<Guid>(quoteSql, new { tenant });
                Assert.Equal(quotes.Order(), (await repo.GetQuoteRegisterAsync(tenant)).Select(q => q.QuoteId).Order());
                var queue = await db.QueryAsync<Guid>(quoteSql + " AND (q.IsSelected=1 OR q.IsRecommended=1 OR q.AnnualPremium>0 OR NULLIF(q.Status,N'') IS NOT NULL)", new { tenant });
                Assert.Equal(queue.Order(), (await repo.GetBindQueueAsync(tenant)).Select(q => q.QuoteId).Order());
                var policies = (await db.QueryAsync<Guid>("SELECT PolicyId FROM Submissions.BoundPolicy WHERE TenantId=@tenant AND IsDeleted=0", new { tenant })).ToArray();
                var actual = new List<Guid>();
                for (int page = 1; page <= 1 + policies.Length / size; page++)
                {
                    var result = await repo.SearchPoliciesAsync(tenant, null, null, null, page, size);
                    Assert.Equal(policies.Length, result.TotalCount);
                    actual.AddRange(result.Items.Select(p => p.PolicyId));
                }
                Assert.Equal(policies.Order(), actual.Order());
            }
        });

    [LocalCopyFact]
    public async Task FinancialIntegrity_RequiresCurrentIndependentReviewWithoutPosting()
        => await WithCopyAsync(async (factory, db) =>
        {
            Assert.StartsWith("AgencyBinder_LeadTest_", db.Database);
            await db.ExecuteAsync("""
                IF DB_NAME() NOT LIKE 'AgencyBinder[_]LeadTest[_]%' THROW 53610,'Disposable copy required',1;
                SELECT * INTO #journals FROM Finance.JournalEntry;
                SELECT * INTO #ledger FROM Finance.GeneralLedgerEntry;
                SELECT InvoiceId,TotalAmount,BalanceAmount INTO #invoices FROM Billing.Invoice;
                SELECT PaymentId,TotalAmount,Amount INTO #payments FROM Billing.Payment;
                DROP VIEW IF EXISTS Finance.IntegrityFinding;
                DROP VIEW IF EXISTS Finance.IntegrityStatus;
                DROP TABLE IF EXISTS Finance.IntegrityEvent;
                DROP TABLE IF EXISTS Finance.IntegrityCase;
                """);
            using var stream = typeof(FinancialIntegrityRepository).Assembly.GetManifestResourceStream("Ams.Infrastructure.Migrations.0406_FinancialIntegrity.sql");
            Assert.NotNull(stream);
            using var reader = new StreamReader(stream);
            using (var tx = db.BeginTransaction())
            {
                foreach (var batch in System.Text.RegularExpressions.Regex.Split(await reader.ReadToEndAsync(), @"(?im)^\s*GO\s*$"))
                    if (!string.IsNullOrWhiteSpace(batch)) await db.ExecuteAsync(batch, transaction: tx);
                tx.Commit();
            }
            var (tenant, admin, staff) = await db.QuerySingleAsync<(Guid, Guid, Guid)>("""
                SELECT TOP 1 u.TenantId,u.UserId,v.UserId FROM IAM.[User] u
                JOIN IAM.UserRole ur ON ur.UserId=u.UserId AND ur.TenantId=u.TenantId AND ur.IsActive=1 AND ur.IsDeleted=0
                JOIN IAM.Role r ON r.RoleId=ur.RoleId AND r.TenantId=u.TenantId AND r.RoleCode='TENANT_ADMIN'
                JOIN IAM.[User] v ON v.TenantId=u.TenantId AND v.UserId<>u.UserId AND v.IsActive=1 AND v.IsDeleted=0
                WHERE u.IsDeleted=0 AND u.IsActive=1 AND NOT EXISTS(SELECT 1 FROM IAM.UserRole a WHERE a.UserId=v.UserId AND a.RoleId=r.RoleId)
                ORDER BY u.UserId,v.UserId
                """);
            var repo = new FinancialIntegrityRepository(factory);
            var ct = CancellationToken.None;
            Assert.Equal(53601, (await Assert.ThrowsAsync<SqlException>(() => repo.ReadAsync(Guid.NewGuid(), admin, ct))).Number);
            Assert.Equal(53601, (await Assert.ThrowsAsync<SqlException>(() => repo.ReadAsync(tenant, staff, ct))).Number);
            await db.ExecuteAsync("""
                INSERT IAM.UserRole(UserId,RoleId,TenantId,IsActive,IsDeleted) SELECT @staff,RoleId,@tenant,1,0 FROM IAM.Role WHERE TenantId=@tenant AND RoleCode='ACCOUNTING';
                INSERT IAM.UserPermission(UserPermissionId,TenantId,UserId,PermissionId,IsGranted,CreatedDateUtc,IsDeleted)
                SELECT NEWID(),@tenant,@staff,PermissionId,1,SYSUTCDATETIME(),0 FROM IAM.Permission p WHERE TenantId=@tenant AND PermissionCode IN ('FINANCE_VIEW','COMMISSION_VIEW','BILLING_VIEW') AND IsDeleted=0
                AND NOT EXISTS(SELECT 1 FROM IAM.UserPermission up WHERE up.UserId=@staff AND up.PermissionId=p.PermissionId);
                """, new { tenant, staff });
            var f = (await repo.ReadAsync(tenant, staff, ct)).Findings.First();
            Task<Guid> Submit(Guid actor) => repo.SubmitAsync(tenant, actor, new(f.Area, f.EntityId, f.Evidence, "Review source"), ct);
            var id = await Submit(admin);
            Task<Guid> Decide(Guid actor, string? evidence, bool approve = true, string status = "Pending") => repo.DecideAsync(tenant, actor, id, new(approve, "Independent review", evidence, status), ct);
            Assert.Equal(53601, (await Assert.ThrowsAsync<SqlException>(() => Decide(admin, f.Evidence))).Number);
            Assert.Equal(53601, (await Assert.ThrowsAsync<SqlException>(() => Decide(staff, f.Evidence))).Number);
            Assert.Equal(53602, (await Assert.ThrowsAsync<SqlException>(() => Submit(staff))).Number);
            await db.ExecuteAsync("""
                IF NOT EXISTS(SELECT 1 FROM IAM.Permission WHERE TenantId=@tenant AND PermissionCode='FINANCE_MANAGE')
                    INSERT IAM.Permission(TenantId,PermissionCode,ModuleCode,PermissionName,PermissionActionId)
                    SELECT @tenant,'FINANCE_MANAGE','Finance','Manage finance',PermissionActionId FROM IAM.Permission WHERE TenantId=@tenant AND PermissionCode='BILLING_MANAGE';
                INSERT IAM.UserPermission(UserPermissionId,TenantId,UserId,PermissionId,IsGranted,CreatedDateUtc,IsDeleted)
                SELECT NEWID(),@tenant,@staff,PermissionId,1,SYSUTCDATETIME(),0 FROM IAM.Permission WHERE TenantId=@tenant AND PermissionCode='FINANCE_MANAGE';
                """, new { tenant, staff });
            Assert.Equal(53602, (await Assert.ThrowsAsync<SqlException>(() => Decide(staff, f.Evidence + " stale"))).Number);
            await Decide(staff, f.Evidence, false);
            id = await Submit(staff);
            await Decide(admin, f.Evidence);
            Assert.Equal(53602, (await Assert.ThrowsAsync<SqlException>(() => Decide(admin, f.Evidence, false))).Number);
            var report = await repo.ReadAsync(tenant, admin, ct);
            Assert.Equal("Review", Assert.Single(report.Cases).StatusCode);
            Assert.Equal(4, report.History.Count);
            Assert.Equal(53600, (await Assert.ThrowsAsync<SqlException>(() => db.ExecuteAsync("DELETE Finance.IntegrityEvent"))).Number);
            await db.ExecuteAsync("""
                IF EXISTS(SELECT * FROM #journals EXCEPT SELECT * FROM Finance.JournalEntry) OR EXISTS(SELECT * FROM Finance.JournalEntry EXCEPT SELECT * FROM #journals)
                OR EXISTS(SELECT * FROM #ledger EXCEPT SELECT * FROM Finance.GeneralLedgerEntry) OR EXISTS(SELECT * FROM Finance.GeneralLedgerEntry EXCEPT SELECT * FROM #ledger)
                OR EXISTS(SELECT * FROM #invoices EXCEPT SELECT InvoiceId,TotalAmount,BalanceAmount FROM Billing.Invoice)
                OR EXISTS(SELECT * FROM #payments EXCEPT SELECT PaymentId,TotalAmount,Amount FROM Billing.Payment)
                    THROW 53611,'Unexpected financial mutation',1;
                """);
        });

    [LocalCopyFact]
    public async Task CarrierIntegrity_RequiresIndependentApprovalAndFreshEvidence()
        => await WithCopyAsync(async (factory, db) =>
        {
            Assert.StartsWith("AgencyBinder_LeadTest_", db.Database);
            await db.ExecuteAsync("""
                IF DB_NAME() NOT LIKE 'AgencyBinder[_]LeadTest[_]%' THROW 53510,'Disposable copy required',1;
                DROP VIEW IF EXISTS Agency.VerifiedCarrierRepair;
                DROP VIEW IF EXISTS Agency.CarrierIntegrityFinding;
                DROP VIEW IF EXISTS Agency.CarrierIntegrityStatus;
                DROP TABLE IF EXISTS Agency.CarrierIntegrityEvent;
                DROP TABLE IF EXISTS Agency.CarrierIntegrityCase;
                """);
            using var stream = typeof(CarrierIntegrityRepository).Assembly.GetManifestResourceStream("Ams.Infrastructure.Migrations.0405_CarrierIntegrity.sql");
            Assert.NotNull(stream);
            using var reader = new StreamReader(stream);
            using (var tx = db.BeginTransaction())
            {
                foreach (var batch in System.Text.RegularExpressions.Regex.Split(await reader.ReadToEndAsync(), @"(?im)^\s*GO\s*$"))
                    if (!string.IsNullOrWhiteSpace(batch)) await db.ExecuteAsync(batch, transaction: tx);
                tx.Commit();
            }
            var (tenant, admin, reviewer) = await db.QuerySingleAsync<(Guid, Guid, Guid)>("""
                SELECT TOP 1 u.TenantId,u.UserId,v.UserId FROM IAM.[User] u
                JOIN IAM.UserRole ur ON ur.UserId=u.UserId AND ur.TenantId=u.TenantId AND ur.IsActive=1 AND ur.IsDeleted=0
                JOIN IAM.Role r ON r.RoleId=ur.RoleId AND r.TenantId=u.TenantId AND r.RoleCode='TENANT_ADMIN'
                JOIN IAM.[User] v ON v.TenantId=u.TenantId AND v.UserId<>u.UserId AND v.IsActive=1 AND v.IsDeleted=0
                WHERE u.IsDeleted=0 AND u.IsActive=1 ORDER BY u.UserId,v.UserId
                """);
            var repo = new CarrierIntegrityRepository(factory);
            var ct = CancellationToken.None;
            Assert.Equal(53501, (await Assert.ThrowsAsync<SqlException>(() => repo.ReadAsync(Guid.NewGuid(), admin, ct))).Number);
            await db.ExecuteAsync("""
                INSERT IAM.UserPermission(UserPermissionId,TenantId,UserId,PermissionId,IsGranted,CreatedDateUtc,IsDeleted)
                SELECT NEWID(),@tenant,@reviewer,PermissionId,1,SYSUTCDATETIME(),0 FROM IAM.Permission WHERE TenantId=@tenant AND PermissionCode='CARRIER_CONFIG_MANAGE' AND IsDeleted=0
                """, new { tenant, reviewer });
            var report = await repo.ReadAsync(tenant, admin, ct);
            Assert.All(new[] { "Ownership", "Orphan", "Duplicate", "Unresolved" }, kind => Assert.Contains(report.Findings, f => f.Kind == kind));
            var orphan = report.Findings.First(f => f.Kind == "Orphan");
            Task<Guid> Submit(CarrierFinding f) => repo.SubmitAsync(tenant, admin, new(f.Kind, f.EntityType, f.EntityId, "Review evidence"), ct);
            Task Decide(Guid id, Guid actor, bool approve = true) => repo.DecideAsync(tenant, actor, id, new(approve, "Evidence checked"), ct);
            var manual = await Submit(orphan);
            Assert.Equal(53501, (await Assert.ThrowsAsync<SqlException>(() => Decide(manual, admin))).Number);
            Assert.Equal(53502, (await Assert.ThrowsAsync<SqlException>(() => Submit(orphan))).Number);
            await Decide(manual, reviewer);
            Assert.Equal("Review", await db.QuerySingleAsync<string>("SELECT StatusCode FROM Agency.CarrierIntegrityCase WHERE CaseId=@manual", new { manual }));
            Assert.Equal(53502, (await Assert.ThrowsAsync<SqlException>(() => Decide(manual, reviewer))).Number);
            var missing = Guid.NewGuid();
            // Create the baseline outside the parameterized batch so the final assertion can read it.
            await db.ExecuteAsync("""
                SELECT TOP (0) p.PolicyId,p.PolicyBindTransactionId,p.QuoteId,q.SubmissionMarketId,r.CommissionExpectedReceivableId,p.CarrierId,p.AnnualPremium,
                    r.ExpectedCommissionAmount,r.ReceivedCommissionAmount,r.ReconciledCommissionAmount
                INTO #chain FROM Submissions.BoundPolicy p JOIN Submissions.Quote q ON q.QuoteId=p.QuoteId
                JOIN Commission.CommissionExpectedReceivable r ON r.PolicyId=p.PolicyId AND r.TenantId=p.TenantId;
                """);
            await db.ExecuteAsync("""
                INSERT #chain
                SELECT TOP 1 p.PolicyId,p.PolicyBindTransactionId,p.QuoteId,q.SubmissionMarketId,r.CommissionExpectedReceivableId,p.CarrierId,p.AnnualPremium
                    ,r.ExpectedCommissionAmount,r.ReceivedCommissionAmount,r.ReconciledCommissionAmount
                FROM Submissions.BoundPolicy p JOIN Submissions.Quote q ON q.QuoteId=p.QuoteId
                JOIN Commission.CommissionExpectedReceivable r ON r.TenantId=p.TenantId AND r.PolicyId=p.PolicyId AND r.CarrierId=p.CarrierId AND r.PremiumAmount=p.AnnualPremium
                JOIN Core.Carrier c ON c.TenantId=p.TenantId AND c.CarrierId=p.CarrierId AND c.CarrierName=r.CarrierName
                WHERE p.TenantId=@tenant AND p.IsDeleted=0 AND r.IsDeleted=0 AND q.QuoteRequestId IS NULL AND q.SubmissionMarketId IS NOT NULL ORDER BY p.PolicyId;
                UPDATE p SET CarrierId=@missing FROM Submissions.BoundPolicy p JOIN #chain x ON x.PolicyId=p.PolicyId;
                UPDATE b SET CarrierId=@missing FROM Submissions.PolicyBindTransaction b JOIN #chain x ON x.PolicyBindTransactionId=b.PolicyBindTransactionId;
                UPDATE q SET CarrierId=@missing FROM Submissions.Quote q JOIN #chain x ON x.QuoteId=q.QuoteId;
                UPDATE m SET CarrierId=@missing FROM Submissions.SubmissionMarket m JOIN #chain x ON x.SubmissionMarketId=m.SubmissionMarketId;
                UPDATE r SET CarrierId=@missing FROM Commission.CommissionExpectedReceivable r JOIN #chain x ON x.CommissionExpectedReceivableId=r.CommissionExpectedReceivableId;
                """, new { tenant, missing });
            var repair = Assert.Single((await repo.ReadAsync(tenant, admin, ct)).Findings, f => f.CarrierId == missing && f.TargetCarrierId.HasValue);
            var stale = await Submit(repair);
            await db.ExecuteAsync("UPDATE Submissions.BoundPolicy SET ModifiedDateUtc=SYSUTCDATETIME() WHERE TenantId=@tenant AND CarrierId=@missing", new { tenant, missing });
            Assert.Equal(53502, (await Assert.ThrowsAsync<SqlException>(() => Decide(stale, reviewer))).Number);
            await Decide(stale, reviewer, false);
            var approved = await Submit(repair);
            await Decide(approved, reviewer);
            Assert.Equal(1, await db.ExecuteScalarAsync<int>("""
                SELECT COUNT(*) FROM #chain x JOIN Submissions.BoundPolicy p ON p.PolicyId=x.PolicyId AND p.CarrierId=x.CarrierId AND p.AnnualPremium=x.AnnualPremium
                JOIN Submissions.PolicyBindTransaction b ON b.PolicyBindTransactionId=x.PolicyBindTransactionId AND b.CarrierId=x.CarrierId AND b.AnnualPremium=x.AnnualPremium
                JOIN Submissions.Quote q ON q.QuoteId=x.QuoteId AND q.CarrierId=x.CarrierId AND q.AnnualPremium=x.AnnualPremium
                JOIN Submissions.SubmissionMarket m ON m.SubmissionMarketId=x.SubmissionMarketId AND m.CarrierId=x.CarrierId
                JOIN Commission.CommissionExpectedReceivable r ON r.CommissionExpectedReceivableId=x.CommissionExpectedReceivableId AND r.CarrierId=x.CarrierId AND r.PremiumAmount=x.AnnualPremium
                WHERE NOT EXISTS (SELECT x.ExpectedCommissionAmount,x.ReceivedCommissionAmount,x.ReconciledCommissionAmount
                                  EXCEPT SELECT r.ExpectedCommissionAmount,r.ReceivedCommissionAmount,r.ReconciledCommissionAmount)
                """));
            Assert.Equal(2, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Agency.CarrierIntegrityEvent WHERE CaseId=@approved", new { approved }));
            Assert.Equal(53500, (await Assert.ThrowsAsync<SqlException>(() => db.ExecuteAsync("DELETE Agency.CarrierIntegrityEvent WHERE CaseId=@approved", new { approved }))).Number);
        });

    private static async Task WithCopyAsync(Func<ISqlConnectionFactory, IDbConnection, Task> exercise)
    {
        var database = "AgencyBinder_LeadTest_" + Guid.NewGuid().ToString("N");
        await using var master = new SqlConnection(Local + ";Initial Catalog=master");
        await master.OpenAsync();
        var paths = await master.QuerySingleAsync<(string Backup, string Data, string Log)>("SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(4000)),CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000)),CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(4000))");
        var backup = Path.Combine(paths.Backup, database + ".bak");
        Assert.False(File.Exists(backup));
        Assert.Null(await master.ExecuteScalarAsync<int?>("SELECT DB_ID(@database)", new { database }));
        try
        {
            await master.ExecuteAsync("BACKUP DATABASE [AmsPoloxi] TO DISK=@backup WITH COPY_ONLY,CHECKSUM", new { backup }, commandTimeout: 300);
            var files = await master.QueryAsync<(string Name, string Type)>("SELECT name,type_desc FROM sys.master_files WHERE database_id=DB_ID('AmsPoloxi')");
            var moves = files.Select(f => $"MOVE N'{f.Name.Replace("'", "''")}' TO N'{Path.Combine(f.Type == "LOG" ? paths.Log : paths.Data, database + (f.Type == "LOG" ? ".ldf" : ".mdf")).Replace("'", "''")}'");
            await master.ExecuteAsync($"RESTORE DATABASE [{database}] FROM DISK=@backup WITH CHECKSUM, RESTRICTED_USER, {string.Join(", ", moves)}", new { backup }, commandTimeout: 300);
            var factory = new CopyFactory(database);
            using var db = await factory.CreateOpenConnectionAsync();
            Assert.Equal(database, db.Database);
            await exercise(factory, db);
        }
        finally
        {
            try { await master.ExecuteAsync($"IF DB_ID(@database) IS NOT NULL DROP DATABASE [{database}]", new { database }); }
            finally { File.Delete(backup); }
        }
    }

    private static async Task ExerciseAsync(ISqlConnectionFactory factory, IDbConnection db)
    {
        var seed = await db.QuerySingleAsync<(Guid TenantId, Guid Actor, string Type, string Priority, string Source, string Service)>("""
            SELECT TOP (1) l.TenantId,u.UserId,l.LeadTypeCode,l.PriorityCode,l.SourceCode,l.InterestedService
            FROM CRM.Lead l JOIN IAM.[User] u ON u.TenantId=l.TenantId AND u.UserId=l.AssignedToUserId
            JOIN CRM.LeadType t ON t.TenantId=l.TenantId AND t.TypeCode=l.LeadTypeCode AND t.IsActive=1 AND t.IsDeleted=0
            WHERE l.IsDeleted=0 AND u.IsDeleted=0 AND u.IsActive=1 AND l.InterestedService IS NOT NULL
            ORDER BY l.LeadId
            """);
        var tenant = seed.TenantId;
        var actor = seed.Actor;
        var group = Guid.NewGuid();
        var name = $"Workflow {group:N}";
        var leads = new LeadRepository(factory);
        var duplicates = new DuplicateRepository(factory);
        Task<Guid> Create(string suffix) => leads.CreateAsync(new CreateLeadRequest
        {
            TenantId = tenant, LeadNumber = $"{group:N}{suffix}", LeadTypeCode = seed.Type,
            FirstName = "Workflow", LastName = group.ToString("N"), AccountName = name,
            Email = $"{group:N}@example.invalid", PriorityCode = seed.Priority, SourceCode = seed.Source,
            InterestedService = seed.Service, AssignedToUserId = actor, CreatedByUserId = actor
        });
        var primary = await Create("A");
        var secondary = await Create("B");
        var activity = await new LeadActivityRepository(factory).CreateAsync(new CreateLeadActivityRequest
        {
            TenantId = tenant, LeadId = secondary, ActivityTypeCode = await db.QuerySingleAsync<string>("SELECT TOP 1 ActivityTypeCode FROM CRM.LeadActivityType WHERE TenantId=@tenant AND IsActive=1 AND IsDeleted=0 ORDER BY SortOrder", new { tenant }),
            Subject = name, ActivityDate = DateTime.UtcNow.AddDays(-1).Date, IsCompleted = true, CreatedByUserId = actor
        });
        await db.ExecuteAsync("""
            INSERT CRM.DuplicateGroup(GroupId,TenantId,EntityType,MatchKey,MatchReasons,ConfidenceScore,StatusCode,PrimaryRecordId,PrimaryName,DetectedDateUtc,CreatedByUserId,IsDeleted)
            VALUES(@groupId,@tenant,'Lead',@name,'Identical test pair',100,'Under Review',@secondary,@name,SYSUTCDATETIME(),@actor,0);
            INSERT CRM.DuplicateRecord(DuplicateRecordId,GroupId,RecordId,RecordName,IsPrimary,SourceSystem,CreatedDateUtc,IsDeleted)
            SELECT NEWID(),@groupId,LeadId,@name,IIF(LeadId=@secondary,1,0),'CRM',SYSUTCDATETIME(),0 FROM CRM.Lead WHERE TenantId=@tenant AND LeadId IN (@primary,@secondary);
            """, new { groupId = group, tenant, primary, secondary, name, actor });
        await duplicates.SetPrimaryAsync(group, new DuplicateSetPrimaryRequest { TenantId = tenant, PrimaryRecordId = primary, ModifiedByUserId = actor });
        var decision = new DuplicateResolveRequest { TenantId = tenant, ExpectedPrimaryRecordId = primary, ResolvedByUserId = actor };
        await duplicates.MergeAsync(group, decision);
        Assert.Equal(53433, (await Assert.ThrowsAsync<SqlException>(() => duplicates.MergeAsync(group, decision))).Number);
        Assert.Equal(1, await db.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM CRM.Lead l JOIN CRM.LeadActivity a ON a.TenantId=l.TenantId AND a.LeadId=l.LeadId AND a.ActivityDate=l.LastActivityDateUtc
            JOIN CRM.Lead s ON s.TenantId=l.TenantId AND s.LeadId=@secondary AND s.IsDeleted=1
            JOIN CRM.DuplicateGroup g ON g.TenantId=l.TenantId AND g.GroupId=@groupId AND g.PrimaryRecordId=l.LeadId AND g.StatusCode='Merged'
            WHERE l.TenantId=@tenant AND l.LeadId=@primary AND l.IsDeleted=0 AND a.ActivityId=@activity AND a.IsDeleted=0
            """, new { tenant, primary, secondary, activity, groupId = group }));
        var request = new ConvertLeadRequest { TenantId = tenant, LeadId = primary, AccountName = name, OpportunityName = name, LineOfBusiness = seed.Service, ConvertedByUserId = actor, OwnerUserId = actor, CreateSubmissionDraft = true };
        var result = await leads.ConvertAsync(request);
        var retry = await leads.ConvertAsync(request);
        Assert.True(result.SubmissionDraftCreated);
        Assert.Equal(result.LeadConversionId, retry.LeadConversionId);
        Assert.Equal(result.SubmissionId, retry.SubmissionId);
        Assert.Equal(1, await db.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM CRM.LeadConversion c
            JOIN CRM.Lead l ON l.TenantId=c.TenantId AND l.LeadId=c.LeadId AND l.AccountId=c.AccountId AND l.IsDeleted=0
            JOIN Client.Account a ON a.TenantId=c.TenantId AND a.AccountId=c.AccountId AND a.IsDeleted=0
            JOIN Client.Contact p ON p.TenantId=c.TenantId AND p.ContactId=c.ContactId AND p.IsDeleted=0
            JOIN CRM.Opportunity o ON o.TenantId=c.TenantId AND o.OpportunityId=c.OpportunityId AND o.AccountId=c.AccountId AND o.LeadId=c.LeadId AND o.IsDeleted=0
            JOIN Submissions.Submission s ON s.TenantId=c.TenantId AND s.OpportunityId=o.OpportunityId AND s.AccountId=c.AccountId AND s.IsDeleted=0
            WHERE c.TenantId=@tenant AND c.LeadId=@primary AND c.IsDeleted=0 AND s.SubmissionId=c.SubmissionId
            """, new { tenant, primary }));

        var links = await db.QuerySingleAsync<(Guid AccountId, Guid ContactId, Guid OpportunityId)>(
            "SELECT AccountId,ContactId,OpportunityId FROM CRM.LeadConversion WHERE TenantId=@tenant AND LeadId=@primary AND IsDeleted=0", new { tenant, primary });
        var accountOnly = Guid.NewGuid().ToString("N");
        Assert.Equal(1, await db.ExecuteAsync("UPDATE Client.Account SET AccountName=@accountOnly WHERE TenantId=@tenant AND AccountId=@AccountId", new { tenant, links.AccountId, accountOnly }));
        var contacts = new ContactRepository(factory);
        var accounts = new AccountRepository(factory);
        var contactPage = await contacts.SearchAsync(tenant, accountOnly, 1, 1);
        Assert.Equal(1, contactPage.TotalCount);
        Assert.Equal(links.ContactId, Assert.Single(contactPage.Items).ContactId);
        var opportunityPage = await new OpportunityRepository(factory).SearchAsync(tenant, accountOnly, 1, 1);
        Assert.Equal(1, opportunityPage.TotalCount);
        Assert.Equal(links.OpportunityId, Assert.Single(opportunityPage.Items).OpportunityId);
        Assert.Equal(53443, (await Assert.ThrowsAsync<SqlException>(() => contacts.DeleteAsync(links.ContactId, actor))).Number);
        Assert.Equal(53442, (await Assert.ThrowsAsync<SqlException>(() => accounts.DeleteAsync(links.AccountId, actor))).Number);
        Assert.Equal(links.ContactId, Assert.Single((await contacts.SearchAsync(tenant, accountOnly)).Items).ContactId);

        var latest = await db.QuerySingleAsync<(Guid TenantId, Guid AccountId, string AccountNumber, DateTime Occurred)>("""
            SELECT TOP (1) a.TenantId,a.AccountId,a.AccountNumber,MAX(x.OccurredAtUtc)
            FROM Client.Account a JOIN Client.AccountActivity x ON x.TenantId=a.TenantId AND x.AccountId=a.AccountId
            WHERE a.IsDeleted=0 AND x.IsDeleted=0 AND a.AccountNumber IS NOT NULL
            GROUP BY a.TenantId,a.AccountId,a.AccountNumber ORDER BY MAX(x.OccurredAtUtc) DESC,a.AccountId
            """);
        var register = await accounts.SearchAsync(latest.TenantId, latest.AccountNumber);
        Assert.Equal(latest.Occurred, Assert.Single(register.Items, a => a.AccountId == latest.AccountId).LastActivityDate);
    }
}
