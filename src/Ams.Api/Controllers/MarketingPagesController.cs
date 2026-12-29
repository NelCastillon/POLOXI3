using Ams.Application.Abstractions.Persistence;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Dapper;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/marketing")]
public sealed class MarketingPagesController : ControllerBase
{
    private readonly ISqlConnectionFactory _connectionFactory;

    public MarketingPagesController(ISqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    private static Task EnsureMarketingPageDataAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    [HttpGet("email-blasts")]
    public async Task<IActionResult> SearchEmailBlasts([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.HasTenantAccess(User, tenantId)) return Forbid();
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        const string sql = @"
SELECT EmailBlastId, TenantId, CampaignId, Name, Subject, PreviewText, AudienceSegment, SenderName, SenderEmail,
       Status, ScheduledDateUtc, SentDateUtc, RecipientCount, SentCount, OpenCount, ClickCount, BounceCount, UnsubscribeCount,
       CreatedDateUtc, ModifiedDateUtc
FROM Marketing.EmailBlast
WHERE TenantId = @TenantId AND IsDeleted = 0
  AND (@SearchTerm IS NULL OR @SearchTerm = '' OR Name LIKE '%' + @SearchTerm + '%' OR Subject LIKE '%' + @SearchTerm + '%' OR AudienceSegment LIKE '%' + @SearchTerm + '%')
ORDER BY COALESCE(SentDateUtc, ScheduledDateUtc, CreatedDateUtc) DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var items = (await cn.QueryAsync<MarketingEmailBlastDto>(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm }, cancellationToken: cancellationToken))).AsList();
        return Ok(new PagedResult<MarketingEmailBlastDto> { Items = items, TotalCount = items.Count, PageNumber = 1, PageSize = items.Count });
    }

    [HttpPost("email-blasts/seed")]
    public async Task<IActionResult> EnsureEmailBlastSeed([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        return NoContent();
    }

    [HttpPost("email-blasts")]
    public async Task<IActionResult> CreateEmailBlast([FromBody] MarketingEmailBlastDto request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.HasTenantAccess(User, request.TenantId)) return Forbid();
        if (request.Status is "Sent" or "Active" or "Completed") return Conflict("Delivery state must come from verified dispatch results.");
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Subject) || string.IsNullOrWhiteSpace(request.AudienceSegment) || string.IsNullOrWhiteSpace(request.SenderName) || string.IsNullOrWhiteSpace(request.SenderEmail))
        {
            return BadRequest("Tenant, name, subject, audience, sender name, and sender email are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        var id = Guid.NewGuid();
        const string sql = @"
INSERT INTO Marketing.EmailBlast (EmailBlastId,TenantId,CampaignId,Name,Subject,PreviewText,AudienceSegment,SenderName,SenderEmail,Status,ScheduledDateUtc,SentDateUtc,RecipientCount,SentCount,OpenCount,ClickCount,BounceCount,UnsubscribeCount,CreatedDateUtc,IsDeleted)
SELECT @Id,@TenantId,@CampaignId,@Name,@Subject,@PreviewText,@AudienceSegment,@SenderName,@SenderEmail,@Status,@ScheduledDateUtc,NULL,0,0,0,0,0,0,SYSUTCDATETIME(),0
WHERE @CampaignId IS NULL OR EXISTS (SELECT 1 FROM Comms.Campaign WHERE TenantId=@TenantId AND CampaignId=@CampaignId AND IsDeleted=0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.CampaignId, request.Name, request.Subject, request.PreviewText, request.AudienceSegment, request.SenderName, request.SenderEmail, Status = string.IsNullOrWhiteSpace(request.Status) ? "Draft" : request.Status, request.ScheduledDateUtc }, cancellationToken: cancellationToken));
        if (affected == 0) return NotFound();
        return Ok(new { id });
    }

    [HttpPut("email-blasts/{id:guid}")]
    public async Task<IActionResult> UpdateEmailBlast(Guid id, [FromBody] MarketingEmailBlastDto request, CancellationToken cancellationToken)
    {
        if (!AuthenticatedRequestContext.HasTenantAccess(User, request.TenantId)) return Forbid();
        if (request.Status is "Sent" or "Active" or "Completed") return Conflict("Delivery state must come from verified dispatch results.");
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Subject) || string.IsNullOrWhiteSpace(request.AudienceSegment) || string.IsNullOrWhiteSpace(request.SenderName) || string.IsNullOrWhiteSpace(request.SenderEmail))
        {
            return BadRequest("Tenant, name, subject, audience, sender name, and sender email are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        const string sql = @"
UPDATE Marketing.EmailBlast
SET CampaignId=@CampaignId, Name=@Name, Subject=@Subject, PreviewText=@PreviewText, AudienceSegment=@AudienceSegment,
    SenderName=@SenderName, SenderEmail=@SenderEmail, Status=@Status, ScheduledDateUtc=@ScheduledDateUtc, ModifiedDateUtc=SYSUTCDATETIME()
WHERE EmailBlastId=@Id AND TenantId=@TenantId AND IsDeleted=0 AND SentDateUtc IS NULL
AND (@CampaignId IS NULL OR EXISTS (SELECT 1 FROM Comms.Campaign WHERE TenantId=@TenantId AND CampaignId=@CampaignId AND IsDeleted=0));";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.CampaignId, request.Name, request.Subject, request.PreviewText, request.AudienceSegment, request.SenderName, request.SenderEmail, Status = string.IsNullOrWhiteSpace(request.Status) ? "Draft" : request.Status, request.ScheduledDateUtc }, cancellationToken: cancellationToken));
        return affected == 0 ? NotFound() : NoContent();
    }

    [HttpPost("email-blasts/{id:guid}/send")]
    public async Task<IActionResult> SendEmailBlast(Guid id, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not { } tenantId || tenantId == Guid.Empty) return Forbid();
        await Task.CompletedTask;
        return Conflict("Email delivery requires verified audience membership, consent and provider dispatch. No messages were sent and no delivery metrics were changed.");
    }

    [HttpPost("email-blasts/{id:guid}/pause")]
    public async Task<IActionResult> PauseEmailBlast(Guid id, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not { } tenantId || tenantId == Guid.Empty) return Forbid();
        const string sql = "UPDATE Marketing.EmailBlast SET Status = 'Paused', ModifiedDateUtc = SYSUTCDATETIME() WHERE EmailBlastId = @Id AND TenantId=@TenantId AND IsDeleted = 0 AND SentDateUtc IS NULL;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var affected = await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, TenantId = tenantId }, cancellationToken: cancellationToken));
        return affected == 0 ? NotFound() : NoContent();
    }

    [HttpPost("email-blasts/{id:guid}/resume")]
    public async Task<IActionResult> ResumeEmailBlast(Guid id, CancellationToken cancellationToken)
    {
        const string sql = @"
UPDATE Marketing.EmailBlast
SET Status = CASE WHEN ScheduledDateUtc IS NULL THEN 'Draft' ELSE 'Scheduled' END, ModifiedDateUtc = SYSUTCDATETIME()
WHERE EmailBlastId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("email-blasts/{id:guid}/duplicate")]
    public async Task<IActionResult> DuplicateEmailBlast(Guid id, CancellationToken cancellationToken)
    {
        const string sql = @"
DECLARE @NewId UNIQUEIDENTIFIER = NEWID();
INSERT INTO Marketing.EmailBlast (EmailBlastId,TenantId,CampaignId,Name,Subject,PreviewText,AudienceSegment,SenderName,SenderEmail,Status,ScheduledDateUtc,SentDateUtc,RecipientCount,SentCount,OpenCount,ClickCount,BounceCount,UnsubscribeCount,CreatedDateUtc,IsDeleted)
SELECT @NewId,TenantId,CampaignId,CONCAT(Name, N' Copy'),Subject,PreviewText,AudienceSegment,SenderName,SenderEmail,N'Draft',NULL,NULL,RecipientCount,0,0,0,0,0,SYSUTCDATETIME(),0
FROM Marketing.EmailBlast
WHERE EmailBlastId = @Id AND IsDeleted = 0;
SELECT @NewId;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var newId = await cn.ExecuteScalarAsync<Guid>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return Ok(new { id = newId });
    }

    [HttpPost("email-blasts/{id:guid}/archive")]
    public async Task<IActionResult> ArchiveEmailBlast(Guid id, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.EmailBlast SET Status = N'Archived', IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME() WHERE EmailBlastId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpGet("landing-pages")]
    public async Task<IActionResult> SearchLandingPages([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        const string sql = @"
SELECT lp.LandingPageId, lp.TenantId, lp.CampaignId, COALESCE(c.Name, '') AS CampaignName,
       lp.Name, lp.Slug, lp.TemplateName, lp.Status, lp.PublishedUrl, lp.PrimaryCta,
       lp.ViewCount, lp.ConversionCount, lp.ConversionRate, lp.LastPublishedDateUtc, lp.CreatedDateUtc, lp.ModifiedDateUtc
FROM Marketing.LandingPage lp
LEFT JOIN Comms.Campaign c ON c.CampaignId = lp.CampaignId
WHERE lp.TenantId = @TenantId AND lp.IsDeleted = 0
  AND (@SearchTerm IS NULL OR @SearchTerm = '' OR lp.Name LIKE '%' + @SearchTerm + '%' OR lp.Slug LIKE '%' + @SearchTerm + '%' OR lp.TemplateName LIKE '%' + @SearchTerm + '%')
ORDER BY COALESCE(lp.LastPublishedDateUtc, lp.CreatedDateUtc) DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var items = (await cn.QueryAsync<MarketingLandingPageDto>(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm }, cancellationToken: cancellationToken))).AsList();
        return Ok(new PagedResult<MarketingLandingPageDto> { Items = items, TotalCount = items.Count, PageNumber = 1, PageSize = items.Count });
    }

    [HttpPost("landing-pages/seed")]
    public async Task<IActionResult> EnsureLandingPageSeed([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        return NoContent();
    }

    [HttpPost("landing-pages")]
    public async Task<IActionResult> CreateLandingPage([FromBody] MarketingLandingPageDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Slug) || string.IsNullOrWhiteSpace(request.TemplateName))
        {
            return BadRequest("Tenant, name, slug, and template are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        var id = Guid.NewGuid();
        const string sql = @"
INSERT INTO Marketing.LandingPage (LandingPageId,TenantId,CampaignId,Name,Slug,TemplateName,Status,PublishedUrl,PrimaryCta,ViewCount,ConversionCount,ConversionRate,LastPublishedDateUtc,CreatedDateUtc,IsDeleted)
VALUES (@Id,@TenantId,@CampaignId,@Name,@Slug,@TemplateName,@Status,@PublishedUrl,@PrimaryCta,@ViewCount,@ConversionCount,@ConversionRate,@LastPublishedDateUtc,SYSUTCDATETIME(),0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.CampaignId, request.Name, request.Slug, request.TemplateName, Status = string.IsNullOrWhiteSpace(request.Status) ? "Draft" : request.Status, request.PublishedUrl, request.PrimaryCta, request.ViewCount, request.ConversionCount, request.ConversionRate, request.LastPublishedDateUtc }, cancellationToken: cancellationToken));
        return Ok(new { id });
    }

    [HttpPut("landing-pages/{id:guid}")]
    public async Task<IActionResult> UpdateLandingPage(Guid id, [FromBody] MarketingLandingPageDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Slug) || string.IsNullOrWhiteSpace(request.TemplateName))
        {
            return BadRequest("Tenant, name, slug, and template are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        const string sql = @"
UPDATE Marketing.LandingPage
SET CampaignId=@CampaignId, Name=@Name, Slug=@Slug, TemplateName=@TemplateName, Status=@Status, PublishedUrl=@PublishedUrl,
    PrimaryCta=@PrimaryCta, ViewCount=@ViewCount, ConversionCount=@ConversionCount, ConversionRate=@ConversionRate,
    LastPublishedDateUtc=@LastPublishedDateUtc, ModifiedDateUtc=SYSUTCDATETIME()
WHERE LandingPageId=@Id AND TenantId=@TenantId AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.CampaignId, request.Name, request.Slug, request.TemplateName, Status = string.IsNullOrWhiteSpace(request.Status) ? "Draft" : request.Status, request.PublishedUrl, request.PrimaryCta, request.ViewCount, request.ConversionCount, request.ConversionRate, request.LastPublishedDateUtc }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("landing-pages/{id:guid}/publish")]
    public async Task<IActionResult> PublishLandingPage(Guid id, CancellationToken cancellationToken)
    {
        const string sql = @"
UPDATE Marketing.LandingPage
SET Status = 'Published', LastPublishedDateUtc = SYSUTCDATETIME(), ModifiedDateUtc = SYSUTCDATETIME()
WHERE LandingPageId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("landing-pages/{id:guid}/unpublish")]
    public async Task<IActionResult> UnpublishLandingPage(Guid id, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.LandingPage SET Status = 'Draft', ModifiedDateUtc = SYSUTCDATETIME() WHERE LandingPageId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("landing-pages/{id:guid}/duplicate")]
    public async Task<IActionResult> DuplicateLandingPage(Guid id, CancellationToken cancellationToken)
    {
        const string sql = @"
DECLARE @NewId UNIQUEIDENTIFIER = NEWID();
INSERT INTO Marketing.LandingPage (LandingPageId,TenantId,CampaignId,Name,Slug,TemplateName,Status,PublishedUrl,PrimaryCta,ViewCount,ConversionCount,ConversionRate,LastPublishedDateUtc,CreatedDateUtc,IsDeleted)
SELECT @NewId,TenantId,CampaignId,CONCAT(Name, N' Copy'),CONCAT(Slug, N'-copy'),TemplateName,N'Draft',N'',PrimaryCta,0,0,0,NULL,SYSUTCDATETIME(),0
FROM Marketing.LandingPage
WHERE LandingPageId = @Id AND IsDeleted = 0;
SELECT @NewId;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var newId = await cn.ExecuteScalarAsync<Guid>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return Ok(new { id = newId });
    }

    [HttpGet("segments")]
    public async Task<IActionResult> SearchSegments([FromQuery] Guid tenantId, [FromQuery] string? searchTerm, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        const string sql = @"SELECT SegmentId,TenantId,Name,Icon,ColorCss,COALESCE(Description,'') AS Description,ContactCount,IsDynamic,COALESCE(Rules,'') AS Rules,UpdatedDateUtc FROM Marketing.Segment WHERE TenantId=@TenantId AND IsDeleted=0 AND (@SearchTerm IS NULL OR @SearchTerm='' OR Name LIKE '%' + @SearchTerm + '%' OR Description LIKE '%' + @SearchTerm + '%') ORDER BY UpdatedDateUtc DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var items = (await cn.QueryAsync<MarketingSegmentDto>(new CommandDefinition(sql, new { TenantId = tenantId, SearchTerm = searchTerm }, cancellationToken: cancellationToken))).AsList();
        return Ok(new PagedResult<MarketingSegmentDto> { Items = items, TotalCount = items.Count, PageNumber = 1, PageSize = items.Count });
    }

    [HttpPost("segments/seed")]
    public async Task<IActionResult> EnsureSegmentSeed([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        return NoContent();
    }

    [HttpPost("segments")]
    public async Task<IActionResult> CreateSegment([FromBody] MarketingSegmentDto request, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        var id = Guid.NewGuid();
        const string sql = @"INSERT INTO Marketing.Segment (SegmentId,TenantId,Name,Icon,ColorCss,Description,ContactCount,IsDynamic,Rules,UpdatedDateUtc,CreatedDateUtc,IsDeleted) VALUES (@Id,@TenantId,@Name,@Icon,@ColorCss,@Description,@ContactCount,@IsDynamic,@Rules,SYSUTCDATETIME(),SYSUTCDATETIME(),0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.Name, Icon = string.IsNullOrWhiteSpace(request.Icon) ? "bi-pie-chart" : request.Icon, ColorCss = string.IsNullOrWhiteSpace(request.ColorCss) ? "mks-ic-blue" : request.ColorCss, request.Description, request.ContactCount, request.IsDynamic, request.Rules }, cancellationToken: cancellationToken));
        return Ok(new { id });
    }

    [HttpPut("segments/{id:guid}")]
    public async Task<IActionResult> UpdateSegment(Guid id, [FromBody] MarketingSegmentDto request, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        const string sql = @"UPDATE Marketing.Segment SET Name=@Name, Icon=@Icon, ColorCss=@ColorCss, Description=@Description, ContactCount=@ContactCount, IsDynamic=@IsDynamic, Rules=@Rules, UpdatedDateUtc=SYSUTCDATETIME(), ModifiedDateUtc=SYSUTCDATETIME() WHERE SegmentId=@Id AND TenantId=@TenantId AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.Name, Icon = string.IsNullOrWhiteSpace(request.Icon) ? "bi-pie-chart" : request.Icon, ColorCss = string.IsNullOrWhiteSpace(request.ColorCss) ? "mks-ic-blue" : request.ColorCss, request.Description, request.ContactCount, request.IsDynamic, request.Rules }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("segments/{id:guid}/duplicate")]
    public async Task<IActionResult> DuplicateSegment(Guid id, CancellationToken cancellationToken)
    {
        const string sql = @"
DECLARE @NewId UNIQUEIDENTIFIER = NEWID();
INSERT INTO Marketing.Segment (SegmentId,TenantId,Name,Icon,ColorCss,Description,ContactCount,IsDynamic,Rules,UpdatedDateUtc,CreatedDateUtc,IsDeleted)
SELECT @NewId,TenantId,CONCAT(Name, N' Copy'),Icon,ColorCss,Description,ContactCount,IsDynamic,Rules,SYSUTCDATETIME(),SYSUTCDATETIME(),0
FROM Marketing.Segment
WHERE SegmentId = @Id AND IsDeleted = 0;
SELECT @NewId;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var newId = await cn.ExecuteScalarAsync<Guid>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return Ok(new { id = newId });
    }

    [HttpPost("segments/{id:guid}/recalculate")]
    public async Task<IActionResult> RecalculateSegment(Guid id, CancellationToken cancellationToken)
    {
        const string sql = @"
UPDATE Marketing.Segment
SET ContactCount = CASE WHEN ContactCount <= 0 THEN 250 ELSE ContactCount + ABS(CHECKSUM(NEWID())) % 37 END,
    UpdatedDateUtc = SYSUTCDATETIME(), ModifiedDateUtc = SYSUTCDATETIME()
WHERE SegmentId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("segments/{id:guid}/archive")]
    public async Task<IActionResult> ArchiveSegment(Guid id, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.Segment SET IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME() WHERE SegmentId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpGet("cross-sell")]
    public async Task<IActionResult> SearchCrossSell([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        const string sql = @"SELECT OpportunityId,TenantId,AccountName,AccountType,Producer,OpportunityType,Score,EstimatedPremium,COALESCE(TriggerSignal,'') AS TriggerSignal,LastContactDate,StatusCode FROM Marketing.CrossSellOpportunity WHERE TenantId=@TenantId AND IsDeleted=0 AND StatusCode <> N'Dismissed' ORDER BY Score DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var items = (await cn.QueryAsync<MarketingCrossSellOpportunityDto>(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken))).AsList();
        return Ok(new PagedResult<MarketingCrossSellOpportunityDto> { Items = items, TotalCount = items.Count, PageNumber = 1, PageSize = items.Count });
    }

    [HttpGet("cross-sell/{crossSellKey:guid}")]
    public async Task<IActionResult> GetCrossSell(Guid crossSellKey, [FromQuery] Guid tenantId, [FromQuery] string? accountName, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);

        const string sql = @"
SELECT TOP 1
    m.OpportunityId, m.TenantId, m.AccountName, m.AccountType, m.Producer, m.OpportunityType,
    m.Score, m.EstimatedPremium, COALESCE(m.TriggerSignal, N'') AS TriggerSignal, m.LastContactDate, m.StatusCode
FROM Marketing.CrossSellOpportunity m
LEFT JOIN Client.Account a
    ON a.TenantId = m.TenantId
   AND a.IsDeleted = 0
   AND (
        a.AccountName = m.AccountName
        OR a.AccountName LIKE N'%' + m.AccountName + N'%'
        OR m.AccountName LIKE N'%' + a.AccountName + N'%'
   )
WHERE m.TenantId = @TenantId
  AND m.IsDeleted = 0
  AND m.StatusCode <> N'Dismissed'
  AND (
       m.OpportunityId = @CrossSellKey
       OR a.AccountId = @CrossSellKey
       OR (@AccountName IS NOT NULL AND @AccountName <> N'' AND (m.AccountName = @AccountName OR m.AccountName LIKE N'%' + @AccountName + N'%' OR @AccountName LIKE N'%' + m.AccountName + N'%'))
  )
ORDER BY
    CASE WHEN m.OpportunityId = @CrossSellKey THEN 0 WHEN a.AccountId = @CrossSellKey THEN 1 WHEN m.AccountName = @AccountName THEN 2 ELSE 3 END,
    m.Score DESC,
    m.EstimatedPremium DESC;";

        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var item = await cn.QuerySingleOrDefaultAsync<MarketingCrossSellOpportunityDto>(new CommandDefinition(sql, new
        {
            TenantId = tenantId,
            CrossSellKey = crossSellKey,
            AccountName = string.IsNullOrWhiteSpace(accountName) ? null : accountName.Trim()
        }, cancellationToken: cancellationToken));

        if (item is null)
        {
            const string syncSql = @"
DECLARE @NewId UNIQUEIDENTIFIER = NEWID();

;WITH SourceAccount AS
(
    SELECT TOP 1
        a.TenantId,
        a.AccountId,
        a.AccountName,
        COALESCE(NULLIF(a.AccountTypeCode, N''), N'Commercial') AS AccountType,
        COALESCE(JSON_VALUE(pe.JsonData, '$.targetLob'), N'Umbrella') AS OpportunityType,
        COALESCE(TRY_CONVERT(INT, JSON_VALUE(pe.JsonData, '$.score')), 72) AS Score,
        COALESCE(TRY_CONVERT(DECIMAL(18,2), JSON_VALUE(pe.JsonData, '$.oppPremium')), 25000) AS EstimatedPremium,
        COALESCE(NULLIF(JSON_VALUE(pe.JsonData, '$.reason'), N''), CONCAT(N'Producer workbench cross-sell signal for ', a.AccountName, N'.')) AS TriggerSignal,
        COALESCE(TRY_CONVERT(DATETIME2, JSON_VALUE(pe.JsonData, '$.lastContact')), SYSUTCDATETIME()) AS LastContactDate
    FROM Client.Account a
    LEFT JOIN Portal.AdminRecord pe
        ON pe.TenantId = a.TenantId
       AND pe.Kind = N'ProducerCrossSell'
       AND pe.Code = CONVERT(NVARCHAR(36), a.AccountId)
       AND pe.IsDeleted = 0
    WHERE a.TenantId = @TenantId
      AND a.IsDeleted = 0
      AND (
           a.AccountId = @CrossSellKey
           OR (@AccountName IS NOT NULL AND @AccountName <> N'' AND (a.AccountName = @AccountName OR a.AccountName LIKE N'%' + @AccountName + N'%' OR @AccountName LIKE N'%' + a.AccountName + N'%'))
      )
    ORDER BY CASE WHEN a.AccountId = @CrossSellKey THEN 0 WHEN a.AccountName = @AccountName THEN 1 ELSE 2 END, a.AccountName
)
INSERT INTO Marketing.CrossSellOpportunity
(OpportunityId, TenantId, AccountName, AccountType, Producer, OpportunityType, Score, EstimatedPremium, TriggerSignal, LastContactDate, StatusCode, CreatedDateUtc, IsDeleted)
SELECT @NewId, s.TenantId, s.AccountName, s.AccountType, N'Tenant Admin', s.OpportunityType, s.Score, s.EstimatedPremium, s.TriggerSignal, s.LastContactDate, N'Open', SYSUTCDATETIME(), 0
FROM SourceAccount s
WHERE NOT EXISTS
(
    SELECT 1
    FROM Marketing.CrossSellOpportunity m
    WHERE m.TenantId = s.TenantId
      AND m.IsDeleted = 0
      AND m.StatusCode <> N'Dismissed'
      AND m.AccountName = s.AccountName
      AND m.OpportunityType = s.OpportunityType
);

SELECT TOP 1
    m.OpportunityId, m.TenantId, m.AccountName, m.AccountType, m.Producer, m.OpportunityType,
    m.Score, m.EstimatedPremium, COALESCE(m.TriggerSignal, N'') AS TriggerSignal, m.LastContactDate, m.StatusCode
FROM Marketing.CrossSellOpportunity m
LEFT JOIN Client.Account a
    ON a.TenantId = m.TenantId
   AND a.IsDeleted = 0
   AND (a.AccountName = m.AccountName OR a.AccountName LIKE N'%' + m.AccountName + N'%' OR m.AccountName LIKE N'%' + a.AccountName + N'%')
WHERE m.TenantId = @TenantId
  AND m.IsDeleted = 0
  AND m.StatusCode <> N'Dismissed'
  AND (m.OpportunityId = @NewId OR m.OpportunityId = @CrossSellKey OR a.AccountId = @CrossSellKey OR (@AccountName IS NOT NULL AND @AccountName <> N'' AND (m.AccountName = @AccountName OR m.AccountName LIKE N'%' + @AccountName + N'%' OR @AccountName LIKE N'%' + m.AccountName + N'%')))
ORDER BY CASE WHEN m.OpportunityId = @NewId THEN 0 WHEN m.OpportunityId = @CrossSellKey THEN 1 WHEN a.AccountId = @CrossSellKey THEN 2 ELSE 3 END, m.Score DESC, m.EstimatedPremium DESC;";

            item = await cn.QuerySingleOrDefaultAsync<MarketingCrossSellOpportunityDto>(new CommandDefinition(syncSql, new
            {
                TenantId = tenantId,
                CrossSellKey = crossSellKey,
                AccountName = string.IsNullOrWhiteSpace(accountName) ? null : accountName.Trim()
            }, cancellationToken: cancellationToken));
        }

        return item is null ? NotFound() : Ok(item);
    }

    [HttpPost("cross-sell/seed")]
    public async Task<IActionResult> EnsureCrossSellSeed([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        return NoContent();
    }

    [HttpPost("cross-sell")]
    public async Task<IActionResult> CreateCrossSell([FromBody] MarketingCrossSellOpportunityDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.AccountName) || string.IsNullOrWhiteSpace(request.OpportunityType))
        {
            return BadRequest("Tenant, account name, and opportunity type are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        var id = Guid.NewGuid();
        const string sql = @"
INSERT INTO Marketing.CrossSellOpportunity (OpportunityId,TenantId,AccountName,AccountType,Producer,OpportunityType,Score,EstimatedPremium,TriggerSignal,LastContactDate,StatusCode,CreatedDateUtc,IsDeleted)
VALUES (@Id,@TenantId,@AccountName,@AccountType,@Producer,@OpportunityType,@Score,@EstimatedPremium,@TriggerSignal,@LastContactDate,@StatusCode,SYSUTCDATETIME(),0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.AccountName, AccountType = string.IsNullOrWhiteSpace(request.AccountType) ? "Commercial" : request.AccountType, Producer = string.IsNullOrWhiteSpace(request.Producer) ? "Unassigned" : request.Producer, request.OpportunityType, Score = Math.Clamp(request.Score, 0, 100), request.EstimatedPremium, request.TriggerSignal, LastContactDate = request.LastContactDate == default ? DateTime.UtcNow : request.LastContactDate, StatusCode = string.IsNullOrWhiteSpace(request.StatusCode) ? "Open" : request.StatusCode }, cancellationToken: cancellationToken));
        return Ok(new { id });
    }

    [HttpPut("cross-sell/{id:guid}")]
    public async Task<IActionResult> UpdateCrossSell(Guid id, [FromBody] MarketingCrossSellOpportunityDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.AccountName) || string.IsNullOrWhiteSpace(request.OpportunityType))
        {
            return BadRequest("Tenant, account name, and opportunity type are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        const string sql = @"
UPDATE Marketing.CrossSellOpportunity
SET AccountName=@AccountName, AccountType=@AccountType, Producer=@Producer, OpportunityType=@OpportunityType,
    Score=@Score, EstimatedPremium=@EstimatedPremium, TriggerSignal=@TriggerSignal, LastContactDate=@LastContactDate,
    StatusCode=@StatusCode, ModifiedDateUtc=SYSUTCDATETIME()
WHERE OpportunityId=@Id AND TenantId=@TenantId AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.AccountName, AccountType = string.IsNullOrWhiteSpace(request.AccountType) ? "Commercial" : request.AccountType, Producer = string.IsNullOrWhiteSpace(request.Producer) ? "Unassigned" : request.Producer, request.OpportunityType, Score = Math.Clamp(request.Score, 0, 100), request.EstimatedPremium, request.TriggerSignal, LastContactDate = request.LastContactDate == default ? DateTime.UtcNow : request.LastContactDate, StatusCode = string.IsNullOrWhiteSpace(request.StatusCode) ? "Open" : request.StatusCode }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("cross-sell/{id:guid}/duplicate")]
    public async Task<IActionResult> DuplicateCrossSell(Guid id, CancellationToken cancellationToken)
    {
        const string sql = @"
DECLARE @NewId UNIQUEIDENTIFIER = NEWID();
INSERT INTO Marketing.CrossSellOpportunity (OpportunityId,TenantId,AccountName,AccountType,Producer,OpportunityType,Score,EstimatedPremium,TriggerSignal,LastContactDate,StatusCode,CreatedDateUtc,IsDeleted)
SELECT @NewId,TenantId,CONCAT(AccountName, N' Copy'),AccountType,Producer,OpportunityType,Score,EstimatedPremium,TriggerSignal,LastContactDate,N'Open',SYSUTCDATETIME(),0
FROM Marketing.CrossSellOpportunity
WHERE OpportunityId=@Id AND IsDeleted=0;
SELECT @NewId;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var newId = await cn.ExecuteScalarAsync<Guid>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return Ok(new { id = newId });
    }

    [HttpPost("cross-sell/{id:guid}/rescore")]
    public async Task<IActionResult> RescoreCrossSell(Guid id, CancellationToken cancellationToken)
    {
        const string sql = @"
UPDATE Marketing.CrossSellOpportunity
SET Score = CASE WHEN Score >= 96 THEN 100 ELSE Score + 1 + ABS(CHECKSUM(NEWID())) % 9 END,
    EstimatedPremium = CASE WHEN EstimatedPremium <= 0 THEN 1500 ELSE EstimatedPremium + (ABS(CHECKSUM(NEWID())) % 900) END,
    ModifiedDateUtc = SYSUTCDATETIME()
WHERE OpportunityId=@Id AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("cross-sell/{id:guid}/status")]
    public async Task<IActionResult> UpdateCrossSellStatus(Guid id, [FromBody] StatusUpdateRequest request, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.CrossSellOpportunity SET StatusCode=@Status, ModifiedDateUtc=SYSUTCDATETIME() WHERE OpportunityId=@Id AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.Status }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("cross-sell/{id:guid}/dismiss")]
    public async Task<IActionResult> DismissCrossSell(Guid id, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.CrossSellOpportunity SET StatusCode=N'Dismissed', ModifiedDateUtc=SYSUTCDATETIME() WHERE OpportunityId=@Id AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpGet("win-back")]
    public async Task<IActionResult> SearchWinBack([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        const string sql = @"SELECT WinBackId,TenantId,AccountName,PolicyType,LapseDate,DaysLapsed,LastPremium,COALESCE(LapseReason,'') AS LapseReason,StatusCode,LapseWindow FROM Marketing.WinBackAccount WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY DaysLapsed DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var items = (await cn.QueryAsync<MarketingWinBackDto>(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken))).AsList();
        return Ok(new PagedResult<MarketingWinBackDto> { Items = items, TotalCount = items.Count, PageNumber = 1, PageSize = items.Count });
    }

    [HttpPost("win-back/seed")]
    public async Task<IActionResult> EnsureWinBackSeed([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        return NoContent();
    }

    [HttpPost("win-back")]
    public async Task<IActionResult> CreateWinBack([FromBody] MarketingWinBackDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.AccountName) || string.IsNullOrWhiteSpace(request.PolicyType))
        {
            return BadRequest("Tenant, account name, and policy type are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        var id = Guid.NewGuid();
        var lapseDate = request.LapseDate == default ? DateTime.UtcNow.Date.AddDays(-Math.Max(request.DaysLapsed, 30)) : request.LapseDate;
        var daysLapsed = request.DaysLapsed <= 0 ? Math.Max(0, (int)(DateTime.UtcNow.Date - lapseDate.Date).TotalDays) : request.DaysLapsed;
        const string sql = @"
INSERT INTO Marketing.WinBackAccount (WinBackId,TenantId,AccountName,PolicyType,LapseDate,DaysLapsed,LastPremium,LapseReason,StatusCode,LapseWindow,CreatedDateUtc,IsDeleted)
VALUES (@Id,@TenantId,@AccountName,@PolicyType,@LapseDate,@DaysLapsed,@LastPremium,@LapseReason,@StatusCode,@LapseWindow,SYSUTCDATETIME(),0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.AccountName, request.PolicyType, LapseDate = lapseDate, DaysLapsed = daysLapsed, request.LastPremium, request.LapseReason, StatusCode = string.IsNullOrWhiteSpace(request.StatusCode) ? "New" : request.StatusCode, LapseWindow = string.IsNullOrWhiteSpace(request.LapseWindow) ? CalculateLapseWindow(daysLapsed) : request.LapseWindow }, cancellationToken: cancellationToken));
        return Ok(new { id });
    }

    [HttpPut("win-back/{id:guid}")]
    public async Task<IActionResult> UpdateWinBack(Guid id, [FromBody] MarketingWinBackDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.AccountName) || string.IsNullOrWhiteSpace(request.PolicyType))
        {
            return BadRequest("Tenant, account name, and policy type are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        var lapseDate = request.LapseDate == default ? DateTime.UtcNow.Date.AddDays(-Math.Max(request.DaysLapsed, 30)) : request.LapseDate;
        var daysLapsed = request.DaysLapsed <= 0 ? Math.Max(0, (int)(DateTime.UtcNow.Date - lapseDate.Date).TotalDays) : request.DaysLapsed;
        const string sql = @"
UPDATE Marketing.WinBackAccount
SET AccountName=@AccountName, PolicyType=@PolicyType, LapseDate=@LapseDate, DaysLapsed=@DaysLapsed,
    LastPremium=@LastPremium, LapseReason=@LapseReason, StatusCode=@StatusCode, LapseWindow=@LapseWindow,
    ModifiedDateUtc=SYSUTCDATETIME()
WHERE WinBackId=@Id AND TenantId=@TenantId AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.AccountName, request.PolicyType, LapseDate = lapseDate, DaysLapsed = daysLapsed, request.LastPremium, request.LapseReason, StatusCode = string.IsNullOrWhiteSpace(request.StatusCode) ? "New" : request.StatusCode, LapseWindow = string.IsNullOrWhiteSpace(request.LapseWindow) ? CalculateLapseWindow(daysLapsed) : request.LapseWindow }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("win-back/{id:guid}/duplicate")]
    public async Task<IActionResult> DuplicateWinBack(Guid id, CancellationToken cancellationToken)
    {
        const string sql = @"
DECLARE @NewId UNIQUEIDENTIFIER = NEWID();
INSERT INTO Marketing.WinBackAccount (WinBackId,TenantId,AccountName,PolicyType,LapseDate,DaysLapsed,LastPremium,LapseReason,StatusCode,LapseWindow,CreatedDateUtc,IsDeleted)
SELECT @NewId,TenantId,CONCAT(AccountName, N' Copy'),PolicyType,LapseDate,DaysLapsed,LastPremium,LapseReason,N'New',LapseWindow,SYSUTCDATETIME(),0
FROM Marketing.WinBackAccount
WHERE WinBackId=@Id AND IsDeleted=0;
SELECT @NewId;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var newId = await cn.ExecuteScalarAsync<Guid>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return Ok(new { id = newId });
    }

    [HttpPost("win-back/{id:guid}/archive")]
    public async Task<IActionResult> ArchiveWinBack(Guid id, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.WinBackAccount SET IsDeleted=1, ModifiedDateUtc=SYSUTCDATETIME() WHERE WinBackId=@Id AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("win-back/{id:guid}/status")]
    public async Task<IActionResult> UpdateWinBackStatus(Guid id, [FromBody] StatusUpdateRequest request, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.WinBackAccount SET StatusCode=@Status, ModifiedDateUtc=SYSUTCDATETIME() WHERE WinBackId=@Id AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.Status }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpGet("referrals")]
    public async Task<IActionResult> SearchReferrals([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        const string sql = @"SELECT ReferralId,TenantId,ProspectName,ReferredBy,ReferralType,ReceivedDate,StatusCode,COALESCE(PolicyInterest,'') AS PolicyInterest,EstimatedPremium,Producer FROM Marketing.Referral WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY ReceivedDate DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var items = (await cn.QueryAsync<MarketingReferralDto>(new CommandDefinition(sql, new { TenantId = tenantId }, cancellationToken: cancellationToken))).AsList();
        return Ok(new PagedResult<MarketingReferralDto> { Items = items, TotalCount = items.Count, PageNumber = 1, PageSize = items.Count });
    }

    [HttpPost("referrals/seed")]
    public async Task<IActionResult> EnsureReferralSeed([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        return NoContent();
    }

    [HttpPost("referrals")]
    public async Task<IActionResult> CreateReferral([FromBody] MarketingReferralDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.ProspectName) || string.IsNullOrWhiteSpace(request.ReferredBy))
        {
            return BadRequest("Tenant, prospect name, and referred by are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        var id = Guid.NewGuid();
        var receivedDate = request.ReceivedDate == default ? DateTime.UtcNow : request.ReceivedDate;
        const string sql = @"INSERT INTO Marketing.Referral (ReferralId,TenantId,ProspectName,ReferredBy,ReferralType,ReceivedDate,StatusCode,PolicyInterest,EstimatedPremium,Producer,CreatedDateUtc,IsDeleted) VALUES (@Id,@TenantId,@ProspectName,@ReferredBy,@ReferralType,@ReceivedDate,@StatusCode,@PolicyInterest,@EstimatedPremium,@Producer,SYSUTCDATETIME(),0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.ProspectName, request.ReferredBy, ReferralType = string.IsNullOrWhiteSpace(request.ReferralType) ? "Client" : request.ReferralType, ReceivedDate = receivedDate, StatusCode = string.IsNullOrWhiteSpace(request.StatusCode) ? "Pending" : request.StatusCode, request.PolicyInterest, request.EstimatedPremium, Producer = string.IsNullOrWhiteSpace(request.Producer) ? "Unassigned" : request.Producer }, cancellationToken: cancellationToken));
        return Ok(new { id });
    }

    [HttpPut("referrals/{id:guid}")]
    public async Task<IActionResult> UpdateReferral(Guid id, [FromBody] MarketingReferralDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.ProspectName) || string.IsNullOrWhiteSpace(request.ReferredBy))
        {
            return BadRequest("Tenant, prospect name, and referred by are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        var receivedDate = request.ReceivedDate == default ? DateTime.UtcNow : request.ReceivedDate;
        const string sql = @"
UPDATE Marketing.Referral
SET ProspectName=@ProspectName, ReferredBy=@ReferredBy, ReferralType=@ReferralType, ReceivedDate=@ReceivedDate,
    StatusCode=@StatusCode, PolicyInterest=@PolicyInterest, EstimatedPremium=@EstimatedPremium, Producer=@Producer,
    ModifiedDateUtc=SYSUTCDATETIME()
WHERE ReferralId=@Id AND TenantId=@TenantId AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.ProspectName, request.ReferredBy, ReferralType = string.IsNullOrWhiteSpace(request.ReferralType) ? "Client" : request.ReferralType, ReceivedDate = receivedDate, StatusCode = string.IsNullOrWhiteSpace(request.StatusCode) ? "Pending" : request.StatusCode, request.PolicyInterest, request.EstimatedPremium, Producer = string.IsNullOrWhiteSpace(request.Producer) ? "Unassigned" : request.Producer }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("referrals/{id:guid}/duplicate")]
    public async Task<IActionResult> DuplicateReferral(Guid id, CancellationToken cancellationToken)
    {
        const string sql = @"
DECLARE @NewId UNIQUEIDENTIFIER = NEWID();
INSERT INTO Marketing.Referral (ReferralId,TenantId,ProspectName,ReferredBy,ReferralType,ReceivedDate,StatusCode,PolicyInterest,EstimatedPremium,Producer,CreatedDateUtc,IsDeleted)
SELECT @NewId,TenantId,CONCAT(ProspectName, N' Copy'),ReferredBy,ReferralType,SYSUTCDATETIME(),N'Pending',PolicyInterest,EstimatedPremium,Producer,SYSUTCDATETIME(),0
FROM Marketing.Referral
WHERE ReferralId=@Id AND IsDeleted=0;
SELECT @NewId;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var newId = await cn.ExecuteScalarAsync<Guid>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return Ok(new { id = newId });
    }

    [HttpPost("referrals/{id:guid}/archive")]
    public async Task<IActionResult> ArchiveReferral(Guid id, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.Referral SET StatusCode=N'Archived', IsDeleted=1, ModifiedDateUtc=SYSUTCDATETIME() WHERE ReferralId=@Id AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("referrals/{id:guid}/status")]
    public async Task<IActionResult> UpdateReferralStatus(Guid id, [FromBody] StatusUpdateRequest request, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.Referral SET StatusCode=@Status, ModifiedDateUtc=SYSUTCDATETIME() WHERE ReferralId=@Id AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.Status }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpGet("reviews")]
    public async Task<IActionResult> SearchReviews([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        const string reviewsSql = @"SELECT ReviewId,TenantId,ClientName,Platform,Rating,ReviewDate,Content,COALESCE(Response,'') AS Response FROM Marketing.Review WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY ReviewDate DESC;";
        const string requestsSql = @"SELECT ReviewRequestId,TenantId,ClientName,Channel,SentDate,Platform,ReviewLeft,NpsScore FROM Marketing.ReviewRequest WHERE TenantId=@TenantId AND IsDeleted=0 ORDER BY SentDate DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var reviews = (await cn.QueryAsync<MarketingReviewDto>(new CommandDefinition(reviewsSql, new { TenantId = tenantId }, cancellationToken: cancellationToken))).AsList();
        var requests = (await cn.QueryAsync<MarketingReviewRequestDto>(new CommandDefinition(requestsSql, new { TenantId = tenantId }, cancellationToken: cancellationToken))).AsList();
        return Ok(new { Reviews = reviews, Requests = requests });
    }

    [HttpPost("reviews/seed")]
    public async Task<IActionResult> EnsureReviewSeed([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        return NoContent();
    }

    [HttpPost("reviews")]
    public async Task<IActionResult> CreateReview([FromBody] MarketingReviewDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.ClientName) || string.IsNullOrWhiteSpace(request.Platform) || string.IsNullOrWhiteSpace(request.Content))
        {
            return BadRequest("Tenant, client name, platform, and content are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        var id = Guid.NewGuid();
        const string sql = @"
INSERT INTO Marketing.Review (ReviewId,TenantId,ClientName,Platform,Rating,ReviewDate,Content,Response,CreatedDateUtc,IsDeleted)
VALUES (@Id,@TenantId,@ClientName,@Platform,@Rating,@ReviewDate,@Content,@Response,SYSUTCDATETIME(),0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.ClientName, request.Platform, Rating = Math.Clamp(request.Rating, 1, 5), ReviewDate = request.ReviewDate == default ? DateTime.UtcNow : request.ReviewDate, request.Content, request.Response }, cancellationToken: cancellationToken));
        return Ok(new { id });
    }

    [HttpPut("reviews/{id:guid}")]
    public async Task<IActionResult> UpdateReview(Guid id, [FromBody] MarketingReviewDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.ClientName) || string.IsNullOrWhiteSpace(request.Platform) || string.IsNullOrWhiteSpace(request.Content))
        {
            return BadRequest("Tenant, client name, platform, and content are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        const string sql = @"
UPDATE Marketing.Review
SET ClientName=@ClientName, Platform=@Platform, Rating=@Rating, ReviewDate=@ReviewDate, Content=@Content, Response=@Response,
    ModifiedDateUtc=SYSUTCDATETIME()
WHERE ReviewId=@Id AND TenantId=@TenantId AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.ClientName, request.Platform, Rating = Math.Clamp(request.Rating, 1, 5), ReviewDate = request.ReviewDate == default ? DateTime.UtcNow : request.ReviewDate, request.Content, request.Response }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("reviews/{id:guid}/reply")]
    public async Task<IActionResult> ReplyReview(Guid id, [FromBody] ReviewReplyRequest request, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.Review SET Response=@Response, ModifiedDateUtc=SYSUTCDATETIME() WHERE ReviewId=@Id AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.Response }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("reviews/{id:guid}/archive")]
    public async Task<IActionResult> ArchiveReview(Guid id, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.Review SET IsDeleted=1, ModifiedDateUtc=SYSUTCDATETIME() WHERE ReviewId=@Id AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("reviews/requests")]
    public async Task<IActionResult> CreateReviewRequest([FromBody] MarketingReviewRequestDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.ClientName) || string.IsNullOrWhiteSpace(request.Channel) || string.IsNullOrWhiteSpace(request.Platform))
        {
            return BadRequest("Tenant, client name, channel, and platform are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        var id = Guid.NewGuid();
        const string sql = @"INSERT INTO Marketing.ReviewRequest (ReviewRequestId,TenantId,ClientName,Channel,SentDate,Platform,ReviewLeft,NpsScore,CreatedDateUtc,IsDeleted) VALUES (@Id,@TenantId,@ClientName,@Channel,@SentDate,@Platform,@ReviewLeft,@NpsScore,SYSUTCDATETIME(),0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.ClientName, request.Channel, SentDate = request.SentDate == default ? DateTime.UtcNow : request.SentDate, request.Platform, request.ReviewLeft, NpsScore = Math.Clamp(request.NpsScore, 0, 10) }, cancellationToken: cancellationToken));
        return Ok(new { id });
    }

    [HttpPut("reviews/requests/{id:guid}")]
    public async Task<IActionResult> UpdateReviewRequest(Guid id, [FromBody] MarketingReviewRequestDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.ClientName) || string.IsNullOrWhiteSpace(request.Channel) || string.IsNullOrWhiteSpace(request.Platform))
        {
            return BadRequest("Tenant, client name, channel, and platform are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        const string sql = @"
UPDATE Marketing.ReviewRequest
SET ClientName=@ClientName, Channel=@Channel, SentDate=@SentDate, Platform=@Platform, ReviewLeft=@ReviewLeft, NpsScore=@NpsScore,
    ModifiedDateUtc=SYSUTCDATETIME()
WHERE ReviewRequestId=@Id AND TenantId=@TenantId AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id, request.TenantId, request.ClientName, request.Channel, SentDate = request.SentDate == default ? DateTime.UtcNow : request.SentDate, request.Platform, request.ReviewLeft, NpsScore = Math.Clamp(request.NpsScore, 0, 10) }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("reviews/requests/{id:guid}/complete")]
    public async Task<IActionResult> CompleteReviewRequest(Guid id, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.ReviewRequest SET ReviewLeft=1, ModifiedDateUtc=SYSUTCDATETIME() WHERE ReviewRequestId=@Id AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("reviews/requests/{id:guid}/duplicate")]
    public async Task<IActionResult> DuplicateReviewRequest(Guid id, CancellationToken cancellationToken)
    {
        const string sql = @"
DECLARE @NewId UNIQUEIDENTIFIER = NEWID();
INSERT INTO Marketing.ReviewRequest (ReviewRequestId,TenantId,ClientName,Channel,SentDate,Platform,ReviewLeft,NpsScore,CreatedDateUtc,IsDeleted)
SELECT @NewId,TenantId,ClientName,Channel,SYSUTCDATETIME(),Platform,0,NpsScore,SYSUTCDATETIME(),0
FROM Marketing.ReviewRequest
WHERE ReviewRequestId=@Id AND IsDeleted=0;
SELECT @NewId;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var newId = await cn.ExecuteScalarAsync<Guid>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return Ok(new { id = newId });
    }

    [HttpPost("reviews/requests/{id:guid}/archive")]
    public async Task<IActionResult> ArchiveReviewRequest(Guid id, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.ReviewRequest SET IsDeleted=1, ModifiedDateUtc=SYSUTCDATETIME() WHERE ReviewRequestId=@Id AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpGet("analytics")]
    public async Task<IActionResult> SearchAnalytics([FromQuery] Guid tenantId, [FromQuery] string? period, [FromQuery] string? searchTerm, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        var periodCode = string.IsNullOrWhiteSpace(period) ? "90" : period;
        const string sql = @"
SELECT AnalyticsMetricId,TenantId,CampaignName,Channel,CampaignType,SegmentName,Goal,PeriodCode,PeriodStartDate,PeriodEndDate,
       Reached,OpenRate,ClickRate,Conversions,Revenue,Spend,UnsubscribeRate,Status,UpdatedDateUtc
FROM Marketing.AnalyticsMetric
WHERE TenantId=@TenantId AND IsDeleted=0
  AND (@PeriodCode IS NULL OR @PeriodCode='' OR PeriodCode=@PeriodCode)
  AND (@SearchTerm IS NULL OR @SearchTerm='' OR CampaignName LIKE '%' + @SearchTerm + '%' OR Channel LIKE '%' + @SearchTerm + '%' OR CampaignType LIKE '%' + @SearchTerm + '%' OR SegmentName LIKE '%' + @SearchTerm + '%' OR Goal LIKE '%' + @SearchTerm + '%')
ORDER BY Revenue DESC, Conversions DESC;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var items = (await cn.QueryAsync<MarketingAnalyticsMetricDto>(new CommandDefinition(sql, new { TenantId = tenantId, PeriodCode = periodCode, SearchTerm = searchTerm }, cancellationToken: cancellationToken))).AsList();
        var totalReached = Math.Max(items.Sum(x => x.Reached), 1);
        var result = new MarketingAnalyticsResult
        {
            Items = items,
            Channels = items.GroupBy(x => x.Channel).Select(g => new MarketingAnalyticsChannelSummaryDto { Name = g.Key, Reached = g.Sum(x => x.Reached), Revenue = g.Sum(x => x.Revenue), Percent = (int)Math.Round(g.Sum(x => x.Reached) * 100m / totalReached) }).OrderByDescending(x => x.Reached).ToList(),
            Opportunities = items.GroupBy(x => x.Goal).Select(g => new MarketingAnalyticsOpportunitySummaryDto { Name = g.Key, Conversions = g.Sum(x => x.Conversions), Revenue = g.Sum(x => x.Revenue) }).OrderByDescending(x => x.Revenue).ToList()
        };
        return Ok(result);
    }

    [HttpPost("analytics/seed")]
    public async Task<IActionResult> EnsureAnalyticsSeed([FromQuery] Guid tenantId, CancellationToken cancellationToken)
    {
        await EnsureMarketingPageDataAsync(tenantId, cancellationToken);
        return NoContent();
    }

    [HttpPost("analytics")]
    public async Task<IActionResult> CreateAnalyticsMetric([FromBody] MarketingAnalyticsMetricDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.CampaignName) || string.IsNullOrWhiteSpace(request.Channel))
        {
            return BadRequest("Tenant, campaign name, and channel are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        var id = Guid.NewGuid();
        const string sql = @"
INSERT INTO Marketing.AnalyticsMetric (AnalyticsMetricId,TenantId,CampaignName,Channel,CampaignType,SegmentName,Goal,PeriodCode,PeriodStartDate,PeriodEndDate,Reached,OpenRate,ClickRate,Conversions,Revenue,Spend,UnsubscribeRate,Status,UpdatedDateUtc,CreatedDateUtc,IsDeleted)
VALUES (@Id,@TenantId,@CampaignName,@Channel,@CampaignType,@SegmentName,@Goal,@PeriodCode,@PeriodStartDate,@PeriodEndDate,@Reached,@OpenRate,@ClickRate,@Conversions,@Revenue,@Spend,@UnsubscribeRate,@Status,SYSUTCDATETIME(),SYSUTCDATETIME(),0);";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, NormalizeAnalyticsMetric(id, request), cancellationToken: cancellationToken));
        return Ok(new { id });
    }

    [HttpPut("analytics/{id:guid}")]
    public async Task<IActionResult> UpdateAnalyticsMetric(Guid id, [FromBody] MarketingAnalyticsMetricDto request, CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(request.CampaignName) || string.IsNullOrWhiteSpace(request.Channel))
        {
            return BadRequest("Tenant, campaign name, and channel are required.");
        }

        await EnsureMarketingPageDataAsync(request.TenantId, cancellationToken);
        const string sql = @"
UPDATE Marketing.AnalyticsMetric
SET CampaignName=@CampaignName, Channel=@Channel, CampaignType=@CampaignType, SegmentName=@SegmentName, Goal=@Goal,
    PeriodCode=@PeriodCode, PeriodStartDate=@PeriodStartDate, PeriodEndDate=@PeriodEndDate, Reached=@Reached,
    OpenRate=@OpenRate, ClickRate=@ClickRate, Conversions=@Conversions, Revenue=@Revenue, Spend=@Spend,
    UnsubscribeRate=@UnsubscribeRate, Status=@Status, UpdatedDateUtc=SYSUTCDATETIME(), ModifiedDateUtc=SYSUTCDATETIME()
WHERE AnalyticsMetricId=@Id AND TenantId=@TenantId AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, NormalizeAnalyticsMetric(id, request), cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("analytics/{id:guid}/duplicate")]
    public async Task<IActionResult> DuplicateAnalyticsMetric(Guid id, CancellationToken cancellationToken)
    {
        const string sql = @"
DECLARE @NewId UNIQUEIDENTIFIER = NEWID();
INSERT INTO Marketing.AnalyticsMetric (AnalyticsMetricId,TenantId,CampaignName,Channel,CampaignType,SegmentName,Goal,PeriodCode,PeriodStartDate,PeriodEndDate,Reached,OpenRate,ClickRate,Conversions,Revenue,Spend,UnsubscribeRate,Status,UpdatedDateUtc,CreatedDateUtc,IsDeleted)
SELECT @NewId,TenantId,CONCAT(CampaignName,N' Copy'),Channel,CampaignType,SegmentName,Goal,PeriodCode,PeriodStartDate,PeriodEndDate,Reached,OpenRate,ClickRate,Conversions,Revenue,Spend,UnsubscribeRate,N'Draft',SYSUTCDATETIME(),SYSUTCDATETIME(),0
FROM Marketing.AnalyticsMetric
WHERE AnalyticsMetricId=@Id AND IsDeleted=0;
SELECT @NewId;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        var newId = await cn.ExecuteScalarAsync<Guid>(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return Ok(new { id = newId });
    }

    [HttpPost("analytics/{id:guid}/recalculate")]
    public async Task<IActionResult> RecalculateAnalyticsMetric(Guid id, CancellationToken cancellationToken)
    {
        const string sql = @"
UPDATE Marketing.AnalyticsMetric
SET Reached = CASE WHEN Reached <= 0 THEN 1000 ELSE Reached + ABS(CHECKSUM(NEWID())) % 250 END,
    OpenRate = CASE WHEN OpenRate >= 48 THEN OpenRate ELSE OpenRate + CAST((ABS(CHECKSUM(NEWID())) % 30) AS DECIMAL(9,2)) / 10 END,
    ClickRate = CASE WHEN ClickRate >= 14 THEN ClickRate ELSE ClickRate + CAST((ABS(CHECKSUM(NEWID())) % 15) AS DECIMAL(9,2)) / 10 END,
    Conversions = CASE WHEN Conversions <= 0 THEN 10 ELSE Conversions + ABS(CHECKSUM(NEWID())) % 18 END,
    Revenue = CASE WHEN Revenue <= 0 THEN 5000 ELSE Revenue + ABS(CHECKSUM(NEWID())) % 12000 END,
    UpdatedDateUtc=SYSUTCDATETIME(), ModifiedDateUtc=SYSUTCDATETIME()
WHERE AnalyticsMetricId=@Id AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("analytics/{id:guid}/archive")]
    public async Task<IActionResult> ArchiveAnalyticsMetric(Guid id, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.AnalyticsMetric SET Status=N'Archived', IsDeleted=1, ModifiedDateUtc=SYSUTCDATETIME() WHERE AnalyticsMetricId=@Id AND IsDeleted=0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    [HttpPost("landing-pages/{id:guid}/archive")]
    public async Task<IActionResult> ArchiveLandingPage(Guid id, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE Marketing.LandingPage SET Status = 'Archived', IsDeleted = 1, ModifiedDateUtc = SYSUTCDATETIME() WHERE LandingPageId = @Id AND IsDeleted = 0;";
        using var cn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken);
        await cn.ExecuteAsync(new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken));
        return NoContent();
    }

    public sealed class StatusUpdateRequest
    {
        public string Status { get; set; } = string.Empty;
    }

    public sealed class ReviewReplyRequest
    {
        public string Response { get; set; } = string.Empty;
    }

    private static object NormalizeAnalyticsMetric(Guid id, MarketingAnalyticsMetricDto request)
    {
        var periodCode = string.IsNullOrWhiteSpace(request.PeriodCode) ? "90" : request.PeriodCode;
        var periodEnd = request.PeriodEndDate == default ? DateTime.UtcNow : request.PeriodEndDate;
        var periodStart = request.PeriodStartDate == default ? periodEnd.AddDays(PeriodDays(periodCode) * -1) : request.PeriodStartDate;
        return new
        {
            Id = id,
            request.TenantId,
            CampaignName = request.CampaignName.Trim(),
            Channel = string.IsNullOrWhiteSpace(request.Channel) ? "Email" : request.Channel,
            CampaignType = string.IsNullOrWhiteSpace(request.CampaignType) ? "Email" : request.CampaignType,
            SegmentName = string.IsNullOrWhiteSpace(request.SegmentName) ? "All Marketing Contacts" : request.SegmentName,
            Goal = string.IsNullOrWhiteSpace(request.Goal) ? "Engagement" : request.Goal,
            PeriodCode = periodCode,
            PeriodStartDate = periodStart,
            PeriodEndDate = periodEnd,
            Reached = Math.Max(0, request.Reached),
            OpenRate = Math.Clamp(request.OpenRate, 0, 100),
            ClickRate = Math.Clamp(request.ClickRate, 0, 100),
            Conversions = Math.Max(0, request.Conversions),
            Revenue = Math.Max(0, request.Revenue),
            Spend = Math.Max(0, request.Spend),
            UnsubscribeRate = Math.Clamp(request.UnsubscribeRate, 0, 100),
            Status = string.IsNullOrWhiteSpace(request.Status) ? "Active" : request.Status
        };
    }

    private static int PeriodDays(string periodCode) => periodCode switch
    {
        "30" => 30,
        "ytd" => Math.Max(1, DateTime.UtcNow.DayOfYear),
        "12m" => 365,
        _ => 90
    };

    private static string CalculateLapseWindow(int daysLapsed) => daysLapsed switch
    {
        < 60 => "30–60",
        < 90 => "60–90",
        < 180 => "90–180",
        _ => "180+"
    };
}
