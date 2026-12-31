using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Ams.Api.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.Carriers;
using Ams.Application.Features.Duplicates;
using Ams.Application.Features.LeadActivities;
using Ams.Application.Features.Leads;
using Ams.Infrastructure.Persistence.Repositories;
using Ams.Knowledge.Application.Features.Knowledge;
using Ams.Knowledge.Infrastructure.Configuration;
using Ams.Knowledge.Infrastructure.Persistence;
using Ams.Knowledge.Infrastructure.Persistence.Repositories;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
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
    public async Task CommunicationTransactions_RejectStaleWritesAndRollbackAuditFailure()
        => await WithCopyAsync(async (factory, db) =>
        {
            Assert.StartsWith("AgencyBinder_LeadTest_", db.Database);
            var (tenant, actor, account, contact) = await db.QueryFirstAsync<(Guid,Guid,Guid,Guid)>("""
                SELECT TOP 1 a.TenantId,u.UserId,a.AccountId,c.ContactId FROM Client.Account a
                JOIN Client.Contact c ON c.AccountId=a.AccountId AND c.TenantId=a.TenantId AND c.IsDeleted=0
                JOIN IAM.[User] u ON u.TenantId=a.TenantId AND u.IsDeleted=0 AND u.IsActive=1 WHERE a.IsDeleted=0
                """);
            var context = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] {
                new Claim("tenant_id",tenant.ToString()), new Claim(ClaimTypes.NameIdentifier,actor.ToString()), new Claim(ClaimTypes.Role,"TENANT_ADMIN") }, "Copy")) } };
            var api = new CommunicationPagesController(factory) { ControllerContext=context };
            var email = new CommunicationEmailController(factory) { ControllerContext=context };
            static Guid Created(IActionResult result) => JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(result).Value).GetProperty("id").GetGuid();
            var when = DateTime.UtcNow.Date.AddDays(3).AddHours(11);
            var appt = Created(await api.CreateAppointment(new() { TenantId=tenant, AccountId=account, ContactId=contact, ScheduledDate=when.Date, ScheduledTime=when, SendReminder=true, Status="Scheduled", Type="Coverage Review" }, default));
            var audit = "SELECT COUNT(*) FROM Comms.AppointmentAuditLog WHERE AppointmentId=@appt";
            Assert.IsType<ForbidResult>(await api.UpdateAppointmentStatus(appt, Guid.NewGuid(), new("Cancelled"), default));
            var missing = Guid.NewGuid();
            Assert.IsType<NotFoundResult>(await api.UpdateAppointmentStatus(missing, tenant, new("Cancelled"), default));
            Assert.Equal(0, await db.ExecuteScalarAsync<int>(audit, new { appt=missing }));
            await db.ExecuteAsync("CREATE TRIGGER Comms.CopyAuditError ON Comms.AppointmentAuditLog AFTER INSERT AS BEGIN THROW 53991,'copy rollback',1; END;");
            var error = await Assert.ThrowsAsync<SqlException>(() => api.UpdateAppointmentStatus(appt, tenant, new("Cancelled"), default));
            Assert.Equal(53991,error.Number);
            await db.ExecuteAsync("DROP TRIGGER Comms.CopyAuditError");
            Assert.Equal("Scheduled",await db.ExecuteScalarAsync<string>("SELECT Status FROM Comms.Appointment WHERE AppointmentId=@appt",new { appt }));
            Assert.Equal(1, await db.ExecuteScalarAsync<int>(audit,new { appt }));
            Assert.IsType<ConflictObjectResult>(await email.Reminder(appt,tenant,default));
            await db.ExecuteAsync("""
                UPDATE Client.Contact SET Email=N'isolated@example.invalid' WHERE ContactId=@contact AND TenantId=@tenant;
                UPDATE Core.Tenant SET TimeZoneId='UTC' WHERE TenantId=@tenant;
                INSERT Client.AccountCommunicationPreference(TenantId,AccountId,ContactId,CommunicationPurposeCode,ChannelCode,PreferenceStatusCode,ConsentDateUtc)
                VALUES(@tenant,@account,@contact,'APPOINTMENT_REMINDER','EMAIL','OPTED_IN',SYSUTCDATETIME());
                """,new { tenant,account,contact });
            var queued = await Task.WhenAll(email.Reminder(appt,tenant,default),new CommunicationEmailController(factory) { ControllerContext=context }.Reminder(appt,tenant,default));
            Assert.Single(queued.OfType<AcceptedResult>());
            Assert.Single(queued.OfType<ConflictObjectResult>());
            Assert.Equal(1,await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Core.Notification WHERE EntityId=@appt AND StatusCode='Queued' AND AttemptCount=0 AND SentDateUtc IS NULL",new { appt }));
            Assert.IsType<NoContentResult>(await api.UpdateAppointmentStatus(appt,tenant,new("Cancelled"),default));
            Assert.Equal(0,await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Comms.EligibleEmail WHERE EntityId=@appt",new { appt }));
            var id = Created(await api.CreateOutreach(new() { TenantId=tenant, AccountName="Copy", ContactName="Test", AssignedTo="Before", Status="Open" },default));
            var state = "SELECT AssignedTo FROM Comms.OutreachContact WHERE OutreachContactId=@id";
            Assert.IsType<ConflictObjectResult>(await api.AssignOutreach(tenant,new([id,missing],"After"),default));
            Assert.Equal("Before",await db.ExecuteScalarAsync<string>(state,new { id }));
            var assigned = Assert.IsType<OkObjectResult>(await api.AssignOutreach(tenant,new([id,id],"After"),default));
            Assert.Equal(1,JsonSerializer.SerializeToElement(assigned.Value).GetProperty("count").GetInt32());
            Assert.Equal(1,await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Comms.OutreachAuditLog WHERE OutreachContactId=@id AND ActionName='Assigned'",new { id }));
            Assert.IsType<ConflictObjectResult>(await api.LogOutreachAttempt(id,tenant,new("Reached - Completed",null,null,null,account,missing),default));
            Assert.IsType<NoContentResult>(await api.LogOutreachAttempt(id,tenant,new("Reached - Completed",null,null,null,account,contact),default));
            Assert.Equal(1,await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Comms.OutreachContact WHERE OutreachContactId=@id AND Attempts=1 AND Status='Completed'",new { id }));
            Assert.Equal(1,await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Client.AccountActivity WHERE RelatedEntityId=@id AND AccountId=@account AND TenantId=@tenant",new { id,account,tenant }));
            await db.ExecuteAsync("UPDATE Comms.OutreachContact SET IsDeleted=1 WHERE OutreachContactId=@id",new { id });
            Assert.IsType<ConflictObjectResult>(await api.AssignOutreach(tenant,new([id],"After"),default));
        });

    [LocalCopyFact]
    public async Task CommunicationProposal_RejectsReviewAndExhaustedRetries()
        => await WithCopyAsync(async (factory, db) =>
        {
            Assert.StartsWith("AgencyBinder_LeadTest_",db.Database);
            var (id,tenant) = await db.QueryFirstAsync<(Guid,Guid)>("SELECT TOP 1 d.ProposalDeliveryDispatchId,d.TenantId FROM Submissions.ProposalDeliveryDispatch d JOIN Submissions.Proposal p ON p.LastDeliveryDispatchId=d.ProposalDeliveryDispatchId AND p.TenantId=d.TenantId WHERE d.IsDeleted=0");
            var repo = new SubmissionRepository(factory);
            foreach (var code in new string?[] { "PROVIDER_RESULT_UNKNOWN", "WORKER_CLAIM_EXPIRED", null })
            {
                await db.ExecuteAsync("UPDATE Submissions.ProposalDeliveryDispatch SET StatusCode='Failed',CompletedDateUtc=NULL,ExternalDeliveryId=NULL,ErrorCode=@code,AttemptCount=CASE WHEN @code IS NULL THEN MaxAttempts ELSE 0 END WHERE TenantId=@tenant AND ProposalDeliveryDispatchId=@id",new { id,tenant,code });
                var error = await Assert.ThrowsAsync<SqlException>(() => repo.RetryProposalDeliveryAsync(id,new(tenant,null)));
                Assert.Equal(52044,error.Number);
            }
        });

    [Theory]
    [InlineData("http://portal.example.org/")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://portal.example.org/?token=abc")]
    [InlineData("https://portal.example.org/#fragment")]
    [InlineData("https://name@portal.example.org/")]
    [InlineData("https://intranet/")]
    public void CarrierPortal_RejectsNonPublicOrDecoratedAddresses(string value)
        => Assert.False(CarrierPortalRepository.IsLaunchable(value));

    [LocalCopyFact]
    public async Task CarrierPortal_ReplayAndIndependentReviewWithoutNavigation()
        => await WithCopyAsync(async (factory, db) =>
        {
            Assert.StartsWith("AgencyBinder_LeadTest_",db.Database);
            var readinessPath=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","sql","deployment","CarrierReadiness.sql"));
            using (var checks=await db.QueryMultipleAsync(await File.ReadAllTextAsync(readinessPath)))
            {
                var findings=(await checks.ReadAsync<(Guid Tenant,Guid Submission,Guid? Market,Guid Quote)>()).ToList();
                Assert.Equal(findings.Count,findings.DistinctBy(x=>(x.Tenant,x.Quote)).Count());
                var downloads=(await checks.ReadAsync<(Guid Tenant,Guid Batch)>()).ToList();
                Assert.Equal(downloads.Count,downloads.Distinct().Count());
                await checks.ReadAsync();
                Assert.NotEmpty(await checks.ReadAsync<Guid>());
            }
            using var stream = typeof(CarrierPortalRepository).Assembly.GetManifestResourceStream("Ams.Infrastructure.Migrations.0409_CarrierPortal.sql");
            using var reader = new StreamReader(stream!);
            var script = await reader.ReadToEndAsync();
            for (int i=0; i<2; i++)
            {
                using var tx = db.BeginTransaction();
                await db.ExecuteAsync(script,transaction:tx);
                Assert.Equal(3,await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Platform.OperationalOption WHERE OptionGroupCode='Carrier.PortalLink' AND TenantId IS NULL AND IsDeleted=0",transaction:tx));
                tx.Commit();
            }
            var (tenant,admin,reviewer) = await db.QuerySingleAsync<(Guid,Guid,Guid)>("""
                SELECT TOP 1 u.TenantId,u.UserId,v.UserId FROM IAM.[User] u JOIN IAM.UserRole ur ON ur.UserId=u.UserId AND ur.TenantId=u.TenantId AND ur.IsActive=1 AND ur.IsDeleted=0
                JOIN IAM.Role r ON r.RoleId=ur.RoleId AND r.TenantId=u.TenantId AND r.RoleCode='TENANT_ADMIN'
                JOIN IAM.[User] v ON v.TenantId=u.TenantId AND v.UserId<>u.UserId AND v.IsActive=1 AND v.IsDeleted=0
                WHERE u.IsDeleted=0 AND u.IsActive=1 AND EXISTS(SELECT 1 FROM Core.Carrier c WHERE c.TenantId=u.TenantId AND c.IsActive=1 AND c.IsDeleted=0)
                AND NOT EXISTS(SELECT 1 FROM IAM.UserPermission up JOIN IAM.Permission p ON p.PermissionId=up.PermissionId WHERE up.UserId=v.UserId AND p.PermissionCode='CARRIER_CONFIG_MANAGE') ORDER BY u.UserId,v.UserId
                """);
            var repo = new CarrierPortalRepository(factory);
            var ct = CancellationToken.None;
            Assert.Equal(53501,(await Assert.ThrowsAsync<SqlException>(()=>repo.ReadAsync(Guid.NewGuid(),admin,ct))).Number);
            var report = await repo.ReadAsync(tenant,admin,ct);
            Assert.Equal(await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM (SELECT CarrierId FROM Core.Carrier WHERE TenantId=@tenant AND IsDeleted=0 UNION SELECT CarrierId FROM Agency.Carrier WHERE TenantId=@tenant AND IsDeleted=0) c",new {tenant}),report.Carriers.Count);
            Assert.Equal(await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Integration.CarrierDownloadBatch WHERE TenantId=@tenant AND IsDeleted=0",new {tenant}),report.UnmappedDownloads+report.Carriers.Sum(c=>c.Batches));
            var quotes = await new SubmissionRepository(factory).GetQuoteRegisterAsync(tenant,ct);
            var linked = quotes.First(q=>q.QuoteRequestId.HasValue && q.SubmissionMarketId.HasValue && report.Carriers.Any(c=>c.Active && c.CarrierId==q.CarrierId) && !report.Links.Any(l=>l.CarrierId==q.CarrierId && l.Kind=="Portal"));
            var carrier = linked.CarrierId;
            var submission = linked.SubmissionId;
            var market = linked.SubmissionMarketId!.Value;
            var stale = new Ams.Application.Features.Submissions.RecordSubmissionQuoteResponseRequest(
                tenant,market,null,"Declined",0,null,null,null,null,null,null,null,null,null,null,null,null,null,
                DateTime.UtcNow,null,null,admin,ExpectedQuoteRequestId:Guid.NewGuid());
            var rejected = await Assert.ThrowsAsync<SqlException>(()=>new SubmissionRepository(factory).RecordQuoteResponseAsync(submission,stale,ct));
            Assert.Equal(52018,rejected.Number);
            Assert.Contains("current quote request",rejected.Message);
            using (var tx = db.BeginTransaction())
            {
                var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","Ams.Worker","Submissions"));
                string Batch(string file,string method)
                {
                    var source=File.ReadAllText(Path.Combine(root,file));
                    const string start="const string sql = @\"";
                    var index=source.IndexOf(start,source.IndexOf(method,StringComparison.Ordinal),StringComparison.Ordinal);
                    Assert.True(index>=0);
                    index+=start.Length;
                    return source[index..source.IndexOf("\";",index,StringComparison.Ordinal)].Replace("\"\"","\"");
                }
                var dispatch=Batch("SubmitToMarketDispatchWorkerService.cs","Task<int> ProcessPendingDispatchesAsync");
                var claim=Batch("ApiRatingConnectorWorkerService.cs","Task<IReadOnlyList<ApiRatingTransmission>> ClaimPendingTransmissionsAsync");
                Assert.Contains("TOP (@MaxDispatches)",dispatch);
                Assert.Contains("TOP (@MaxTransmissions)",claim);
                Assert.Equal(0,await db.ExecuteScalarAsync<int>(dispatch,new {MaxDispatches=0},tx));
                Assert.Empty(await db.QueryAsync<Guid>(claim,new {MaxTransmissions=0},tx));
                var requestId=Guid.NewGuid();
                var first=Guid.NewGuid();
                var duplicate=Guid.NewGuid();
                var args=new {tenant,submission,market,carrier,requestId,first,duplicate,admin};
                await db.ExecuteAsync("""
                    UPDATE Submissions.CarrierTransmission SET IsDeleted=1 WHERE TransmissionTypeCode='QuoteRequest' AND ChannelCode='API';
                    INSERT Submissions.QuoteRequest(QuoteRequestId,TenantId,SubmissionId,SubmissionMarketId,CarrierId,QuoteRequestActionCode,QuoteRequestMethodCode,
                        DeliveryMethodCode,QuoteRequestScopeCode,RequestVersion,StatusCode,RequestedDateUtc,RequestedByUserId,CreatedDateUtc,IsDeleted)
                    SELECT @requestId,@tenant,@submission,@market,@carrier,'InitialRequest','ManualUnderwriter','ManualUnderwriter','Package',
                        MAX(RequestVersion)+1,'PendingDispatch',SYSUTCDATETIME(),@admin,SYSUTCDATETIME(),0 FROM Submissions.QuoteRequest WHERE SubmissionMarketId=@market;
                    INSERT Submissions.CarrierTransmission(CarrierTransmissionId,TenantId,SubmissionId,SubmissionMarketId,CarrierId,TransmissionTypeCode,ChannelCode,StatusCode,PayloadJson,CreatedDateUtc,IsDeleted)
                    SELECT id,@tenant,@submission,@market,@carrier,'QuoteRequest','API','Queued',
                        (SELECT @requestId AS quoteRequestId FOR JSON PATH,WITHOUT_ARRAY_WRAPPER),DATEADD(second,offsetSeconds,SYSUTCDATETIME()),0
                    FROM (VALUES(@first,0),(@duplicate,1)) v(id,offsetSeconds);
                    """,args,tx);
                var limit=new {MaxTransmissions=2};
                Assert.Empty(await db.QueryAsync<Guid>(claim,limit,tx));
                await db.ExecuteAsync("UPDATE Submissions.QuoteRequest SET QuoteRequestMethodCode='ApiRating',DeliveryMethodCode='API' WHERE QuoteRequestId=@requestId",args,tx);
                Assert.Equal(first,Assert.Single(await db.QueryAsync<Guid>(claim,limit,tx)));
                Assert.Empty(await db.QueryAsync<Guid>(claim,limit,tx));
                await db.ExecuteAsync("""
                    UPDATE Submissions.CarrierTransmission SET StatusCode='Failed' WHERE CarrierTransmissionId=@first;
                    INSERT Submissions.CarrierTransmissionEvent(CarrierTransmissionEventId,TenantId,CarrierTransmissionId,SubmissionId,SubmissionMarketId,EventCode,EventMessage,EventPayloadJson,CreatedDateUtc,IsDeleted)
                    VALUES(NEWID(),@tenant,@first,@submission,@market,'ApiRatingFailed','Test only','{}',SYSUTCDATETIME(),0);
                    """,args,tx);
                Assert.Empty(await db.QueryAsync<Guid>(claim,limit,tx));
                tx.Rollback();
            }
            Assert.Equal(linked.QuoteRequestId,await db.ExecuteScalarAsync<Guid>("SELECT QuoteRequestId FROM Submissions.QuoteRequest WHERE QuoteRequestId=@QuoteRequestId AND TenantId=@tenant AND SubmissionId=@submission AND SubmissionMarketId=@market AND CarrierId=@carrier",new {linked.QuoteRequestId,tenant,submission,market,carrier}));
            Assert.Contains(await repo.HistoryAsync(tenant,admin,carrier,ct),e=>e.Source=="Quote" && e.SubmissionId==submission && e.Status==linked.Status);
            foreach (var item in report.Carriers.Where(c=>c.Requests>0))
            {
                var events = await repo.HistoryAsync(tenant,admin,item.CarrierId,ct);
                Assert.NotEmpty(events);
                Assert.All(events,e=>Assert.Equal(item.CarrierId,e.CarrierId));
            }
            await db.ExecuteAsync("""
                INSERT IAM.UserPermission(UserPermissionId,TenantId,UserId,PermissionId,IsGranted,CreatedDateUtc,IsDeleted)
                SELECT NEWID(),@tenant,@reviewer,PermissionId,1,SYSUTCDATETIME(),0 FROM IAM.Permission WHERE TenantId=@tenant AND PermissionCode='CARRIER_CONFIG_MANAGE' AND IsDeleted=0
                """,new {tenant,reviewer});
            var request = new CarrierLinkRequest("Portal","https://portal.example.org/","Disposable copy verification only");
            await repo.RequestAsync(tenant,admin,carrier,request,ct);
            var link = (await repo.ReadAsync(tenant,admin,ct)).Links.Single(l=>l.CarrierId==carrier && l.Kind==request.Kind);
            Assert.False(link.CanVerify);
            Assert.DoesNotContain(await repo.MarketLinksAsync(tenant,admin,submission,market,carrier,ct),x=>x.LinkId==link.LinkId);
            Assert.Null(await repo.LaunchAsync(tenant,admin,link.LinkId,ct));
            Assert.Equal(53502,(await Assert.ThrowsAsync<SqlException>(()=>repo.ChangeAsync(tenant,admin,link.LinkId,false,ct))).Number);
            Assert.Contains((await Assert.ThrowsAsync<SqlException>(()=>repo.RequestAsync(tenant,admin,carrier,request,ct))).Number,new[] {2601,2627});
            await repo.ChangeAsync(tenant,reviewer,link.LinkId,false,ct);
            Assert.Equal(request.Destination,await repo.LaunchAsync(tenant,admin,link.LinkId,ct));
            Assert.Contains(await repo.MarketLinksAsync(tenant,admin,submission,market,carrier,ct),x=>x.LinkId==link.LinkId && x.Destination==request.Destination);
            Assert.Empty(await repo.MarketLinksAsync(tenant,admin,Guid.NewGuid(),market,carrier,ct));
            Assert.Empty(await repo.MarketLinksAsync(tenant,admin,submission,Guid.NewGuid(),carrier,ct));
            Assert.Empty(await repo.MarketLinksAsync(tenant,admin,submission,market,Guid.NewGuid(),ct));
            Assert.Equal(53501,(await Assert.ThrowsAsync<SqlException>(()=>repo.MarketLinksAsync(Guid.NewGuid(),admin,submission,market,carrier,ct))).Number);
            await repo.ChangeAsync(tenant,admin,link.LinkId,true,ct);
            Assert.DoesNotContain(await repo.MarketLinksAsync(tenant,admin,submission,market,carrier,ct),x=>x.LinkId==link.LinkId);
            Assert.Null(await repo.LaunchAsync(tenant,admin,link.LinkId,ct));
            Assert.Equal(1,await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Agency.CarrierPortalLink WHERE LinkId=@LinkId AND VerifiedByUserId=@reviewer AND ModifiedByUserId=@admin AND IsDeleted=1",new {link.LinkId,admin,reviewer}));
        });

    [LocalCopyFact]
    public async Task KnowledgeCommunications_ReplaySearchAndNavigate()
        => await WithCopyAsync(async (_, db) =>
        {
            Assert.StartsWith("AgencyBinder_LeadTest_", db.Database);
            var connection = new SqlConnectionStringBuilder(db.ConnectionString);
            Assert.Equal(db.Database, connection.InitialCatalog);
            var factory = new KnowledgeSqlConnectionFactory(Options.Create(new KnowledgeSqlOptions { ConnectionString = connection.ConnectionString }));
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var repository = new KnowledgeRepository(factory, cache);
            var tenant = Guid.NewGuid();
            const string sql = "SELECT COUNT(*) FROM knowledge.WorkflowGuideStep WHERE WorkflowCode='COMMUNICATIONS' AND TenantId IS NULL AND IsDeleted=0";
            using var stream = typeof(KnowledgeDatabaseMigrator).Assembly.GetManifestResourceStream("Ams.Knowledge.Infrastructure.Migrations.0011_CommunicationsGuide.sql");
            using var reader = new StreamReader(stream!);
            var script = await reader.ReadToEndAsync();
            for (var pass = 0; pass < 2; pass++)
            {
                using var tx = db.BeginTransaction();
                await db.ExecuteAsync(script, transaction: tx);
                Assert.Equal(50, await db.ExecuteScalarAsync<int>(sql, transaction: tx));
                tx.Commit();
            }
            var all = new List<WorkflowGuideStepDto>();
            for (int page = 1; ; page++)
            {
                var result = await repository.SearchWorkflowGuideStepsAsync(new(tenant, null, null, null, PageNumber: page));
                all.AddRange(result.Items);
                if (all.Count >= result.TotalCount) break;
                Assert.NotEmpty(result.Items);
            }
            var steps = all.Where(s => s.WorkflowCode == "COMMUNICATIONS").OrderBy(s => s.SequenceNumber).ToArray();
            Assert.Equal(Enumerable.Range(1,50).Select(i=>i*10),steps.Select(s=>s.SequenceNumber));
            var routes = typeof(Ams.Web.Components.Pages.Communications).Assembly.GetTypes()
                .SelectMany(t => t.GetCustomAttributes(typeof(Microsoft.AspNetCore.Components.RouteAttribute),false))
                .Cast<Microsoft.AspNetCore.Components.RouteAttribute>().Select(r => r.Template).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var s in steps)
            {
                Assert.Contains(s.NavigationRoute,routes);
                Assert.DoesNotContain("{",s.NavigationRoute);
                Assert.True(s.StepDescription.Split('|').Length>=3,s.StepCode);
                Assert.False(string.IsNullOrWhiteSpace(s.AlternatePath));
                Assert.False(string.IsNullOrWhiteSpace(s.ValidationRequirements));
                Assert.False(string.IsNullOrWhiteSpace(s.NextUserMove));
            }
            foreach (var (query, code) in new[] { ("appointment reminder", "REMINDER"), ("provider review expired worker claim", "HOLD"), ("batch SMS", "SMS"), ("queue last email", "EMAIL"), ("campaign recipients", "AUDIENCE"), ("retry resend proposal", "RETRY") })
            {
                var terms = GuideSearch.Terms(query);
                Assert.Contains("COMMS_"+code, all.OrderByDescending(s=>GuideSearch.Score(s,terms)).Take(3).Select(s=>s.StepCode));
            }
            var required = await repository.SearchWorkflowGuideStepsAsync(new(tenant,"COMMUNICATIONS",null,null,false));
            Assert.Equal(45,required.Items.Count(s=>s.WorkflowCode=="COMMUNICATIONS"));
        });

    [LocalCopyFact]
    public async Task CommunicationRecipients_RequireExplicitConsent()
        => await WithCopyAsync(async (factory, db) =>
        {
            Assert.StartsWith("AgencyBinder_LeadTest_", db.Database);
            using var stream = typeof(MessageRepository).Assembly.GetManifestResourceStream("Ams.Infrastructure.Migrations.0408_CommunicationRecipients.sql");
            using var reader = new StreamReader(stream!);
            var batches = System.Text.RegularExpressions.Regex.Split(await reader.ReadToEndAsync(), @"(?im)^GO\s*$");
            for (int i = 0; i < 2; i++) foreach (var batch in batches) await db.ExecuteAsync(batch);
            Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Comms.EligibleEmail WHERE TenantId=@tenant", new { tenant=Guid.NewGuid() }));
            Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Comms.EligibleEmail WHERE ContactId IS NULL OR AccountId IS NULL"));
        });

    [LocalCopyFact]
    public async Task CommunicationNotifications_EmptyReadAndRecipientIsolation()
        => await WithCopyAsync(async (factory, db) =>
        {
            Assert.StartsWith("AgencyBinder_LeadTest_", db.Database);
            var repo = new NotificationRepository(factory);
            var empty = Guid.NewGuid();
            Assert.Empty((await repo.SearchAsync(empty, null)).Items);
            Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Core.NotificationSubscription WHERE TenantId=@empty", new { empty }));
            var pair = await db.QuerySingleAsync<(Guid Tenant, Guid First, Guid Second)>("""
                SELECT TOP(1) a.TenantId,a.UserId,b.UserId FROM IAM.[User] a JOIN IAM.[User] b
                ON a.TenantId=b.TenantId AND a.UserId<>b.UserId WHERE a.IsDeleted=0 AND b.IsDeleted=0 AND a.IsActive=1 AND b.IsActive=1
                """);
            Task<Guid> Add(Guid recipient) => repo.CreateAsync(new() { TenantId=pair.Tenant, RecipientUserId=recipient, CreatedByUserId=recipient, Body="Isolated in-app check" });
            var first = await Add(pair.First);
            var second = await Add(pair.Second);
            await Assert.ThrowsAsync<ArgumentException>(() => repo.MarkAllReadAsync(pair.Tenant, Guid.Empty));
            await Assert.ThrowsAsync<ArgumentException>(() => repo.DeleteReadAsync(pair.Tenant, Guid.Empty));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.RetryAsync(first));
            await repo.MarkAllReadAsync(pair.Tenant, pair.First);
            var saved = await repo.GetByIdAsync(first);
            Assert.NotNull(saved);
            Assert.True(saved.IsRead);
            Assert.False(saved.CanRetry);
            Assert.Equal(0, saved.AttemptCount);
            Assert.Null(saved.SentDateUtc);
            Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Core.NotificationDeliveryAttempt WHERE NotificationId=@first", new { first }));
            await repo.DeleteReadAsync(pair.Tenant, pair.First);
            Assert.Null(await repo.GetByIdAsync(first));
            Assert.False((await repo.GetByIdAsync(second))!.IsRead);
        });

    [LocalCopyFact]
    public async Task CommunicationDraft_UsesApprovedTemplateAndHonorsOptOut()
        => await WithCopyAsync(async (factory, db) =>
        {
            Assert.StartsWith("AgencyBinder_LeadTest_", db.Database);
            var source = await db.QuerySingleAsync<(Guid Tenant, Guid Account, string Name, Guid Template, string Channel, int Uses)>("""
                SELECT TOP(1) t.TenantId,a.AccountId,a.AccountName,t.TemplateId,t.Channel,t.UsageCount
                FROM Comms.Template t JOIN Client.Account a ON a.TenantId=t.TenantId AND a.IsDeleted=0
                WHERE t.IsDeleted=0 AND t.Status='Active' AND t.ApprovalStatus='Approved' AND t.ComplianceStatus='Clear'
                AND t.Channel<>'Internal Note' ORDER BY t.TemplateId,a.AccountId
                """);
            var repo = new MessageRepository(factory);
            var id = await repo.SendMessageAsync(new(source.Tenant,source.Name,source.Account.ToString(),source.Channel,
                "Copy-only draft", "Not for delivery", "Normal", "Copy test", source.Template.ToString(), IsDraft:true));
            var saved = await repo.GetThreadByIdAsync(id);
            Assert.NotNull(saved);
            Assert.Equal("Draft", saved.Status);
            Assert.Equal(source.Account.ToString(), saved.AccountId);
            var draft = Assert.Single(saved.Messages);
            Assert.Equal("Draft", draft.DeliveryStatus);
            Assert.Null(draft.DeliveredAtUtc);
            Assert.Equal(source.Uses+1, await db.ExecuteScalarAsync<int>("SELECT UsageCount FROM Comms.Template WHERE TemplateId=@Template", new { source.Template }));
            Assert.Empty(await repo.GetThreadsAsync(new(Guid.NewGuid())));
            await db.ExecuteAsync("UPDATE Comms.MessageThread SET OptedOut=1 WHERE ThreadId=@id", new { id });
            var denied = await Assert.ThrowsAsync<SqlException>(() => repo.ReplyAsync(new(id,"Copy test",source.Channel,"Blocked")));
            Assert.Equal(53702, denied.Number);
            await repo.ReplyAsync(new(id,"Copy test","Internal Note","Private"));
            Assert.Equal(2, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Comms.ThreadMessage WHERE ThreadId=@id AND DeliveredAtUtc IS NULL", new { id }));
        });

    [LocalCopyFact]
    public async Task CommunicationOptions_ReplayWithoutOperationalWrites()
        => await WithCopyAsync(async (factory, db) =>
        {
            using var stream = typeof(MessageRepository).Assembly.GetManifestResourceStream("Ams.Infrastructure.Migrations.0407_CommunicationOptions.sql");
            using var reader = new StreamReader(stream!);
            var sql = await reader.ReadToEndAsync();
            const string counts = "SELECT (SELECT COUNT(*) FROM Comms.ThreadMessage)+(SELECT COUNT(*) FROM Core.Notification)+(SELECT COUNT(*) FROM Comms.Campaign)";
            var before = await db.ExecuteScalarAsync<int>(counts);
            await db.ExecuteAsync(sql);
            const string options = "SELECT COUNT(*) FROM Platform.OperationalOption WHERE TenantId IS NULL AND OptionGroupCode LIKE 'Comms.%'";
            var initial = await db.ExecuteScalarAsync<int>(options);
            await db.ExecuteAsync(sql);
            Assert.Equal(initial, await db.ExecuteScalarAsync<int>(options));
            Assert.Equal(19, await db.ExecuteScalarAsync<int>("SELECT COUNT(DISTINCT OptionGroupCode) FROM Platform.OperationalOption WHERE TenantId IS NULL AND OptionGroupCode LIKE 'Comms.%' AND IsDeleted=0 AND IsActive=1"));
            Assert.Equal(before, await db.ExecuteScalarAsync<int>(counts));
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
