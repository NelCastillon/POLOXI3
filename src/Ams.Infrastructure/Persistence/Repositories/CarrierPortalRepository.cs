using Ams.Application.Abstractions.Persistence;
using Ams.Application.Features.Carriers;
using Dapper;

namespace Ams.Infrastructure.Persistence.Repositories;

public sealed class CarrierPortalRepository(ISqlConnectionFactory factory) : ICarrierPortalRepository
{
    private const string Scope = CarrierIntegrityRepository.Access + DirectorySql;
    private const string DirectorySql = """
        DECLARE @admin bit=IIF(EXISTS(SELECT 1 FROM @roles WHERE RoleCode='TENANT_ADMIN'),1,0);
        DECLARE @carriers TABLE(Id uniqueidentifier PRIMARY KEY,Name nvarchar(500),Registry nvarchar(30),Active bit,AgencyId uniqueidentifier,CoreId uniqueidentifier);
        INSERT @carriers
        SELECT COALESCE(a.CarrierId,c.CarrierId),COALESCE(a.CarrierName,c.CarrierName),
            CASE WHEN a.CarrierId IS NULL THEN 'Core' WHEN c.CarrierId IS NULL THEN 'Agency' ELSE 'Agency + Core' END,
            IIF(ISNULL(a.IsActive,1)=1 AND ISNULL(c.IsActive,1)=1,1,0),a.CarrierId,c.CarrierId
        FROM (SELECT * FROM Agency.Carrier WHERE TenantId=@tenant AND IsDeleted=0) a
        FULL JOIN (SELECT * FROM Core.Carrier WHERE TenantId=@tenant AND IsDeleted=0) c ON a.CarrierId=c.CarrierId;
        DECLARE @kinds TABLE(Code nvarchar(120) PRIMARY KEY, Label nvarchar(240));
        WITH choices AS (SELECT *,ROW_NUMBER() OVER(PARTITION BY OptionCode ORDER BY TenantId DESC,ModifiedDateUtc DESC,OperationalOptionId) rn
            FROM Platform.OperationalOption WHERE OptionGroupCode='Carrier.PortalLink' AND (TenantId=@tenant OR TenantId IS NULL) AND IsDeleted=0)
        INSERT @kinds SELECT OptionCode,DisplayName FROM choices WHERE rn=1 AND IsActive=1;

        """;

    public async Task<CarrierPortalReport> ReadAsync(Guid tenant, Guid actor, CancellationToken ct)
    {
        using var db = await factory.CreateOpenConnectionAsync(ct);
        using var grids = await db.QueryMultipleAsync(new CommandDefinition(Scope + """
            SELECT c.Id CarrierId,c.Name,c.Registry,c.Active,
             (SELECT COUNT(*) FROM Agency.CarrierContact WHERE TenantId=@tenant AND CarrierId=c.Id AND IsActive=1 AND IsDeleted=0) Contacts,
             (SELECT COUNT(*) FROM Agency.CarrierAppointment WHERE TenantId=@tenant AND CarrierId=c.Id AND IsActive=1 AND IsDeleted=0 AND AppointmentDate<=@now AND (ExpirationDate IS NULL OR ExpirationDate>=CONVERT(date,@now))) Appointments,
             b.Batches,(SELECT COUNT(*) FROM Integration.CarrierDownloadException x JOIN Integration.CarrierDownloadItem i ON i.TenantId=x.TenantId AND i.CarrierDownloadItemId=x.CarrierDownloadItemId AND i.IsDeleted=0
                JOIN Integration.CarrierDownloadBatch d ON d.TenantId=i.TenantId AND d.CarrierDownloadBatchId=i.CarrierDownloadBatchId AND d.IsDeleted=0 WHERE d.CarrierId=c.Id AND x.TenantId=@tenant AND x.IsDeleted=0 AND x.ResolvedDateUtc IS NULL) Exceptions,b.LastDownloadUtc,
             (SELECT COUNT(*) FROM Submissions.QuoteRequest r JOIN Submissions.Submission s ON s.TenantId=r.TenantId AND s.SubmissionId=r.SubmissionId AND s.IsDeleted=0 WHERE r.TenantId=@tenant AND r.CarrierId=c.Id AND r.IsDeleted=0) Requests,
             (SELECT COUNT(*) FROM Submissions.CarrierTransmission r JOIN Submissions.Submission s ON s.TenantId=r.TenantId AND s.SubmissionId=r.SubmissionId AND s.IsDeleted=0 WHERE r.TenantId=@tenant AND r.CarrierId=c.Id AND r.IsDeleted=0) Outbound,
             (SELECT COUNT(*) FROM Submissions.CarrierInboundResponse r JOIN Submissions.Submission s ON s.TenantId=r.TenantId AND s.SubmissionId=r.SubmissionId AND s.IsDeleted=0 WHERE r.TenantId=@tenant AND r.CarrierId=c.Id AND r.IsDeleted=0) Inbound,
             (SELECT COUNT(*) FROM Submissions.BindCarrierMessage m JOIN Submissions.PolicyBindTransaction p ON p.TenantId=m.TenantId AND p.PolicyBindTransactionId=m.PolicyBindTransactionId AND p.IsDeleted=0 JOIN Submissions.Submission s ON s.SubmissionId=p.SubmissionId AND s.TenantId=p.TenantId AND s.IsDeleted=0 WHERE m.TenantId=@tenant AND p.CarrierId=c.Id AND m.IsDeleted=0) BindMessages
            FROM @carriers c CROSS APPLY (SELECT COUNT(*) Batches,MAX(ReceivedDateUtc) LastDownloadUtc FROM Integration.CarrierDownloadBatch WHERE TenantId=@tenant AND CarrierId=c.Id AND IsDeleted=0) b ORDER BY c.Name,c.Id;
            SELECT Code,Label FROM @kinds ORDER BY Label;
            SELECT l.LinkId,l.CarrierId,l.Kind,l.Destination,l.Evidence,l.CreatedDateUtc,l.VerifiedDateUtc,
                CAST(IIF(l.CreatedByUserId<>@actor AND l.VerifiedDateUtc IS NULL AND c.Active=1 AND k.Code IS NOT NULL,1,0) AS bit) CanVerify
            FROM Agency.CarrierPortalLink l JOIN @carriers c ON c.Id=l.CarrierId LEFT JOIN @kinds k ON k.Code=l.Kind WHERE l.TenantId=@tenant AND l.IsDeleted=0 ORDER BY l.Kind;
            SELECT COUNT(*) FROM Integration.CarrierDownloadBatch b WHERE b.TenantId=@tenant AND b.IsDeleted=0 AND NOT EXISTS(SELECT 1 FROM @carriers c WHERE c.Id=b.CarrierId);
            SELECT CASE WHEN @admin=1 THEN (SELECT COUNT(*) FROM Integration.IntegrationConfigItem WHERE TenantId=@tenant AND Kind='ComparativeRater' AND IsDeleted=0 AND IsActive=1) END,
              CASE WHEN @admin=1 THEN (SELECT COUNT(*) FROM Portal.AdminRecord WHERE TenantId=@tenant AND Kind='SelfServiceRequest' AND IsDeleted=0) END,
              CASE WHEN @admin=1 THEN (SELECT COUNT(*) FROM Comms.MessageThread WHERE TenantId=@tenant AND IsDeleted=0) END;
            """,new { tenant,actor },cancellationToken:ct));
        var rows = (await grids.ReadAsync<CarrierPortalRow>()).AsList();
        var kinds = (await grids.ReadAsync<CarrierLinkKind>()).AsList();
        var links = (await grids.ReadAsync<CarrierLink>()).AsList();
        var unmapped = await grids.ReadSingleAsync<int>();
        var (raters,requests,threads) = await grids.ReadSingleAsync<(int?,int?,int?)>();
        return new(rows,kinds,links,unmapped,raters,requests,threads);
    }

    public async Task<IReadOnlyList<CarrierEvent>> HistoryAsync(Guid tenant, Guid actor, Guid carrier, CancellationToken ct)
    {
        using var db = await factory.CreateOpenConnectionAsync(ct);
        return (await db.QueryAsync<CarrierEvent>(new CommandDefinition(Scope + """
            IF @admin=0 THROW 53501,'Submission access required.',1;
            WITH events AS (
                SELECT SubmissionId,'Quote request' Source,COALESCE(DeliveryMethodCode,QuoteRequestMethodCode) Channel,StatusCode,RequestedDateUtc AtUtc,QuoteRequestId Id FROM Submissions.QuoteRequest WHERE TenantId=@tenant AND CarrierId=@carrier AND IsDeleted=0
                UNION ALL SELECT q.SubmissionId,'Quote',q.ResponseSourceCode,q.Status,COALESCE(q.QuoteReceivedDateUtc,q.QuotedDateUtc),q.QuoteId FROM Submissions.Quote q JOIN Submissions.Submission parent ON parent.SubmissionId=q.SubmissionId AND parent.TenantId=@tenant AND parent.IsDeleted=0 WHERE q.CarrierId=@carrier AND q.IsDeleted=0
                UNION ALL SELECT SubmissionId,'Transmission',ChannelCode,StatusCode,CreatedDateUtc,CarrierTransmissionId FROM Submissions.CarrierTransmission WHERE TenantId=@tenant AND CarrierId=@carrier AND IsDeleted=0
                UNION ALL SELECT SubmissionId,'Response',SourceChannelCode,StatusCode,ReceivedDateUtc,CarrierInboundResponseId FROM Submissions.CarrierInboundResponse WHERE TenantId=@tenant AND CarrierId=@carrier AND IsDeleted=0
                UNION ALL SELECT p.SubmissionId,CONCAT('Bind · ',m.DirectionCode),m.DeliveryMethodCode,m.StatusCode,COALESCE(m.SentReceivedDateUtc,m.CreatedDateUtc),m.BindCarrierMessageId FROM Submissions.BindCarrierMessage m JOIN Submissions.PolicyBindTransaction p ON p.TenantId=m.TenantId AND p.PolicyBindTransactionId=m.PolicyBindTransactionId AND p.IsDeleted=0 WHERE p.CarrierId=@carrier AND m.TenantId=@tenant AND m.IsDeleted=0)
            SELECT TOP(50) @carrier CarrierId,s.SubmissionId,s.SubmissionNumber,e.Source,COALESCE(e.Channel,'') Channel,e.StatusCode Status,e.AtUtc FROM events e
            JOIN Submissions.Submission s ON s.SubmissionId=e.SubmissionId AND s.TenantId=@tenant AND s.IsDeleted=0 WHERE EXISTS(SELECT 1 FROM @carriers WHERE Id=@carrier) ORDER BY e.AtUtc DESC,e.Id;
            """,new { tenant,actor,carrier },cancellationToken:ct))).AsList();
    }

    public static bool IsLaunchable(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length>512 || value.Any(c => c>127 || char.IsControl(c) || char.IsWhiteSpace(c)) || value.IndexOfAny(['@','?','#','\\','%'])>=0 ||
            !Uri.TryCreate(value,UriKind.Absolute,out var uri) || uri.Scheme!=Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.HostNameType!=UriHostNameType.Dns || uri.IsLoopback) return false;
        var labels = uri.Host.Split('.');
        return labels.Length>=2 && labels.All(x=>x.Length is >0 and <=63 && !x.StartsWith("xn--",StringComparison.OrdinalIgnoreCase) && x[0]!='-' && x[^1]!='-' && x.All(c=>char.IsAsciiLetterOrDigit(c) || c=='-')) &&
            labels[^1] is not ("local" or "internal" or "localhost" or "invalid" or "test" or "example") && labels[^1].All(char.IsAsciiLetter) &&
            uri.AbsolutePath.Split('/').All(x=>x.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) && !value.Contains("/../",StringComparison.Ordinal);
    }

    public async Task RequestAsync(Guid tenant, Guid actor, Guid carrier, CarrierLinkRequest request, CancellationToken ct)
    {
        if (!IsLaunchable(request.Destination) || request.Evidence?.Trim().Length is null or <8 or >240) throw new ArgumentException("Use a public HTTPS landing page without credentials, query or fragment and a verification reference.");
        using var db = await factory.CreateOpenConnectionAsync(ct);
        await db.ExecuteAsync(new CommandDefinition(Scope + """
            INSERT Agency.CarrierPortalLink(TenantId,AgencyCarrierId,CoreCarrierId,Kind,Destination,Evidence,CreatedByUserId)
            SELECT @tenant,AgencyId,CASE WHEN AgencyId IS NULL THEN CoreId END,k.Code,@Destination,@Evidence,@actor FROM @carriers c CROSS JOIN @kinds k WHERE c.Id=@carrier AND c.Active=1 AND k.Code=@Kind;
            IF @@ROWCOUNT<>1 THROW 53502,'Carrier or link type unavailable.',1;
            """,new { tenant,actor,carrier,request.Kind,Destination=new Uri(request.Destination).AbsoluteUri,Evidence=request.Evidence.Trim() },cancellationToken:ct));
    }

    public async Task ChangeAsync(Guid tenant, Guid actor, Guid link, bool retire, CancellationToken ct)
    {
        using var db = await factory.CreateOpenConnectionAsync(ct);
        await db.ExecuteAsync(new CommandDefinition(Scope + """
            UPDATE l SET IsDeleted=@retire,ModifiedByUserId=@actor,ModifiedDateUtc=@now,
              VerifiedByUserId=IIF(@retire=1,l.VerifiedByUserId,@actor),VerifiedDateUtc=IIF(@retire=1,l.VerifiedDateUtc,@now)
            FROM Agency.CarrierPortalLink l JOIN @carriers c ON c.Id=l.CarrierId WHERE l.LinkId=@link AND l.TenantId=@tenant AND l.IsDeleted=0
              AND (@retire=1 OR (l.VerifiedByUserId IS NULL AND l.CreatedByUserId<>@actor AND c.Active=1 AND EXISTS(SELECT 1 FROM @kinds WHERE Code=l.Kind)));
            IF @@ROWCOUNT<>1 THROW 53502,'Link changed or independent review required.',1;
            """,new { tenant,actor,link,retire },cancellationToken:ct));
    }

    public async Task<IReadOnlyList<MarketDestination>> MarketLinksAsync(Guid tenant, Guid actor, Guid submission, Guid market, Guid carrier, CancellationToken ct)
    {
        using var db = await factory.CreateOpenConnectionAsync(ct);
        var rows = await db.QueryAsync<MarketDestination>(new CommandDefinition(CarrierIntegrityRepository.TenantAccess + DirectorySql + """
            SELECT l.LinkId,k.Label,l.Destination FROM Submissions.Submission s
            JOIN Submissions.SubmissionMarket m ON m.TenantId=s.TenantId AND m.SubmissionId=s.SubmissionId AND m.IsDeleted=0
            JOIN @carriers c ON c.Id=m.CarrierId AND c.Active=1
            JOIN Agency.CarrierPortalLink l ON l.TenantId=s.TenantId AND l.CarrierId=c.Id AND (l.AgencyCarrierId=c.AgencyId OR l.CoreCarrierId=c.CoreId)
            JOIN @kinds k ON k.Code=l.Kind
            WHERE s.TenantId=@tenant AND s.SubmissionId=@submission AND s.IsDeleted=0 AND m.SubmissionMarketId=@market AND m.CarrierId=@carrier
              AND l.IsDeleted=0 AND l.VerifiedDateUtc IS NOT NULL AND l.VerifiedByUserId<>l.CreatedByUserId ORDER BY k.Label;
            """,new { tenant,actor,submission,market,carrier,accessCode="SUBMISSION_VIEW" },cancellationToken:ct));
        return rows.Where(x=>IsLaunchable(x.Destination)).ToArray();
    }

    public async Task<string?> LaunchAsync(Guid tenant, Guid actor, Guid link, CancellationToken ct)
    {
        using var db = await factory.CreateOpenConnectionAsync(ct);
        var url = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition(Scope + """
            SELECT l.Destination FROM Agency.CarrierPortalLink l JOIN @carriers c ON c.Id=l.CarrierId AND c.Active=1
            JOIN @kinds k ON k.Code=l.Kind WHERE l.LinkId=@link AND l.TenantId=@tenant AND l.IsDeleted=0 AND l.VerifiedDateUtc IS NOT NULL
              AND ((l.AgencyCarrierId=c.AgencyId) OR (l.CoreCarrierId=c.CoreId));
            """,new { tenant,actor,link },cancellationToken:ct));
        return IsLaunchable(url) ? url : null;
    }
}