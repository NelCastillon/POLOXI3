using Ams.Application.Abstractions.Services;
using Ams.Application.Features.DocumentIntake;
using Ams.Application.Features.Documents;
using Ams.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace Ams.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public sealed class DocumentsController : ControllerBase
{
    private const long MaxVersionFileSizeBytes = 104_857_600;
    private static readonly HashSet<string> AllowedVersionExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".csv", ".png", ".jpg", ".jpeg", ".tif", ".tiff"
    };

    private readonly IDocumentService _service;
    private readonly IDocumentStorageService _storageService;
    private readonly IDocumentIntakeService _documentIntakeService;

    public DocumentsController(IDocumentService service, IDocumentStorageService storageService, IDocumentIntakeService documentIntakeService)
    {
        _service = service;
        _storageService = storageService;
        _documentIntakeService = documentIntakeService;
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        if (item is not null && !CanViewDocument(item.TenantId)) return Forbid();
        return item is null ? NotFound() : Ok(item);
    }

    [HttpGet("{id:guid}/download")]
    public async Task<IActionResult> Download(Guid id, [FromQuery] bool inline = false, CancellationToken cancellationToken = default)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        if (item is null) return NotFound();
        if (!CanViewDocument(item.TenantId)) return Forbid();

        var download = await _storageService.DownloadAsync(item.StoragePath, cancellationToken);
        if (download is null) return NotFound();

        await _service.LogAccessAsync(item.TenantId, item.DocumentId, GetCurrentUserId(), null, inline ? "Preview" : "Download", HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        var contentType = download.ContentType ?? item.ContentType ?? "application/octet-stream";
        return inline ? File(download.Content, contentType) : File(download.Content, contentType, item.FileName);
    }

    [HttpGet("{id:guid}/preview")]
    public async Task<IActionResult> Preview(Guid id, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        if (item is null) return NotFound();
        if (!CanViewDocument(item.TenantId)) return Forbid();

        var download = await _storageService.DownloadAsync(item.StoragePath, cancellationToken);
        if (download is null) return NotFound();

        var contentType = download.ContentType ?? item.ContentType ?? "application/octet-stream";
        if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest("Only image documents can be previewed inline.");
        }

        await _service.LogAccessAsync(item.TenantId, item.DocumentId, GetCurrentUserId(), null, "Preview", HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return File(download.Content, contentType);
    }

    [HttpGet("policies/{policyId:guid}/documents/{documentId:guid}/download")]
    public async Task<IActionResult> DownloadPolicyDocument(Guid policyId, Guid documentId, [FromQuery] Guid tenantId, [FromQuery] bool inline = false, CancellationToken cancellationToken = default)
    {
        if (!AuthenticatedRequestContext.CanViewPolicy(User, tenantId)) return Forbid();
        var item = await _service.GetPolicyDocumentAsync(tenantId, policyId, documentId, cancellationToken);
        if (item is null) return NotFound();

        var download = await _storageService.DownloadAsync(item.StoragePath, cancellationToken);
        if (download is null) return NotFound();

        await _service.LogAccessAsync(tenantId, documentId, AuthenticatedRequestContext.GetUserId(User), null, inline ? "PolicyPreview" : "PolicyDownload", HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        var contentType = download.ContentType ?? item.ContentType ?? "application/octet-stream";
        return inline ? File(download.Content, contentType) : File(download.Content, contentType, item.FileName);
    }

    [HttpGet("policies/{policyId:guid}/documents/{documentId:guid}/preview")]
    public Task<IActionResult> PreviewPolicyDocument(Guid policyId, Guid documentId, [FromQuery] Guid tenantId, CancellationToken cancellationToken)
        => DownloadPolicyDocument(policyId, documentId, tenantId, true, cancellationToken);

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] Guid tenantId, [FromQuery] string? categoryCode, [FromQuery] string? entityName, [FromQuery] Guid? entityId, [FromQuery] string? searchTerm, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 25, CancellationToken cancellationToken = default)
    {
        if (!HasDocumentAccess(tenantId, "DMS.DOCUMENTS.READ", "DOCUMENT_VIEW", "DMS.DOCUMENTS.MANAGE")) return Forbid();
        return Ok(await _service.SearchAsync(tenantId, categoryCode, entityName, entityId, searchTerm, pageNumber, pageSize, cancellationToken));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateDocumentRequest request, CancellationToken cancellationToken)
        => Ok(await _service.CreateAsync(request, cancellationToken));

    [HttpPost("upload")]
    [RequestSizeLimit(104_857_600)]
    public async Task<IActionResult> Upload([FromForm] UploadDocumentForm form, CancellationToken cancellationToken)
    {
        if (form.File is null || form.File.Length == 0)
            return BadRequest("A document file is required.");

        await using var stream = form.File.OpenReadStream();
        var upload = await _storageService.UploadAsync(new DocumentStorageUploadRequest
        {
            TenantId = form.TenantId,
            FileName = form.File.FileName,
            ContentType = form.File.ContentType,
            Content = stream
        }, cancellationToken);

        var documentId = await _service.CreateAsync(new CreateDocumentRequest
        {
            TenantId = form.TenantId,
            DocumentTypeCode = form.DocumentTypeCode,
            CategoryCode = form.CategoryCode,
            FileName = form.FileName ?? form.File.FileName,
            StoragePath = upload.StoragePath,
            ContentType = upload.ContentType ?? form.File.ContentType,
            FileSizeBytes = upload.FileSizeBytes,
            EntityName = form.EntityName,
            EntityId = form.EntityId,
            Description = form.Description,
            Tags = form.Tags,
            RetentionDate = form.RetentionDate,
            UploadedByName = form.UploadedByName,
            CreatedByUserId = form.CreatedByUserId
        }, cancellationToken);

        await _service.LogAccessAsync(form.TenantId, documentId, form.CreatedByUserId ?? GetCurrentUserId(), null, "Upload", HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        await EnsureSubmissionIntakeAsync(form,documentId,cancellationToken);
        return Ok(documentId);
    }

    private async Task EnsureSubmissionIntakeAsync(UploadDocumentForm form,Guid documentId,CancellationToken cancellationToken)
    {
        if (!string.Equals(form.EntityName,"Submission",StringComparison.OrdinalIgnoreCase) || form.EntityId is not Guid submissionId || submissionId==Guid.Empty)
            return;
        if (string.Equals(form.DocumentTypeCode,"QUOTE",StringComparison.OrdinalIgnoreCase) || string.Equals(form.CategoryCode,"QUOTE",StringComparison.OrdinalIgnoreCase))
            return;

        var actorUserId=form.CreatedByUserId ?? GetCurrentUserId() ?? throw new UnauthorizedAccessException("An authenticated user is required to queue Submission document analysis.");
        var correlationId=Guid.NewGuid().ToString("N");
        var intakeId=await _documentIntakeService.CreateAsync(new(
            form.TenantId,
            $"SUBMISSION:{submissionId:D}:DOCUMENT:{documentId:D}",
            DocumentIntakeModules.Submission,
            "SUBMISSION_DOCUMENTS",
            "NORMAL",
            submissionId,
            null,
            correlationId,
            actorUserId),cancellationToken);

        var detail=await _documentIntakeService.GetAsync(form.TenantId,intakeId,cancellationToken)
            ?? throw new InvalidOperationException("The Submission document intake session could not be loaded after upload.");
        if (detail.Session.StatusCode!=DocumentIntakeStatuses.Draft)
            return;

        if (!detail.Documents.Any(document=>document.DocumentId==documentId))
        {
            await _documentIntakeService.AttachDocumentAsync(new(form.TenantId,intakeId,documentId,"SOURCE",null,detail.Documents.Count+1,actorUserId),cancellationToken);
            detail=await _documentIntakeService.GetAsync(form.TenantId,intakeId,cancellationToken)
                ?? throw new InvalidOperationException("The Submission document intake session could not be refreshed after upload.");
        }

        await _documentIntakeService.QueueAsync(new(form.TenantId,intakeId,"Queued Submission document automatically after upload.",correlationId,actorUserId,detail.Session.RowVersion),cancellationToken);
    }

    [HttpPut("metadata")]
    public async Task<IActionResult> UpdateMetadata([FromBody] UpdateDocumentMetadataRequest request, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || tenantId == Guid.Empty) return Forbid();
        if (await CheckDocumentAccessAsync(request.DocumentId, cancellationToken, "DMS.DOCUMENTS.UPDATE", "DMS.DOCUMENTS.MANAGE") is { } denied) return denied;
        request.ModifiedByUserId = GetCurrentUserId();
        return await _service.UpdateMetadataAsync(tenantId, request, cancellationToken) ? NoContent() : NotFound();
    }

    [HttpPost("{id:guid}/archive")]
    public async Task<IActionResult> Archive(Guid id, [FromQuery] Guid? modifiedByUserId, CancellationToken cancellationToken)
    {
        if (await CheckDocumentAccessAsync(id, cancellationToken, "DMS.DOCUMENTS.ARCHIVE", "DMS.DOCUMENTS.MANAGE") is { } denied) return denied;
        await _service.ArchiveAsync(id, GetCurrentUserId(), cancellationToken);
        return NoContent();
    }

    // ── Version control ──────────────────────────────────────

    [HttpGet("{id:guid}/versions")]
    public async Task<IActionResult> GetVersions(Guid id, CancellationToken cancellationToken)
    {
        if (await CheckDocumentAccessAsync(id, cancellationToken, "DMS.DOCUMENTS.READ", "DOCUMENT_VIEW", "DMS.DOCUMENTS.MANAGE") is { } denied) return denied;
        return Ok(await _service.GetVersionsAsync(id, cancellationToken));
    }

    [HttpGet("{id:guid}/versions/{versionId:guid}/download")]
    public async Task<IActionResult> DownloadVersion(Guid id, Guid versionId, CancellationToken cancellationToken)
    {
        if (await CheckDocumentAccessAsync(id, cancellationToken, "DMS.DOCUMENTS.DOWNLOAD", "DMS.DOCUMENTS.MANAGE") is { } denied) return denied;
        var version = await _service.GetVersionAsync(id, versionId, cancellationToken);
        if (version is null) return NotFound();

        var download = await _storageService.DownloadAsync(version.StoragePath, cancellationToken);
        if (download is null) return NotFound();

        await _service.LogAccessAsync(version.TenantId, id, GetCurrentUserId(), null, $"DownloadVersion:{version.VersionNumber}", HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return File(download.Content, download.ContentType ?? version.ContentType ?? "application/octet-stream", version.FileName);
    }

    [HttpPost("versions")]
    public async Task<IActionResult> CreateVersion([FromBody] CreateDocumentVersionRequest request, CancellationToken cancellationToken)
    {
        if (await CheckDocumentAccessAsync(request.DocumentId, cancellationToken, "DMS.DOCUMENTS.VERSION_MANAGE", "DMS.DOCUMENTS.MANAGE") is { } denied) return denied;
        request.CreatedByUserId = GetCurrentUserId();
        return Ok(await _service.CreateVersionAsync(request, cancellationToken));
    }

    [HttpPost("{id:guid}/versions/upload")]
    [RequestSizeLimit(104_857_600)]
    public async Task<IActionResult> UploadVersion(Guid id, [FromForm] UploadDocumentVersionForm form, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        if (item is null) return NotFound();

        if (!HasDocumentAccess(item.TenantId, "DMS.DOCUMENTS.VERSION_MANAGE", "DMS.DOCUMENTS.MANAGE")) return Forbid();
        if (form.File is null || form.File.Length == 0)
            return BadRequest("A document version file is required.");

        if (form.File.Length > MaxVersionFileSizeBytes)
            return BadRequest("The document version file cannot exceed 100 MB.");

        var originalFileName = Path.GetFileName(form.File.FileName);
        var requestedFileName = Path.GetFileName(string.IsNullOrWhiteSpace(form.FileName) ? originalFileName : form.FileName.Trim());
        if (string.IsNullOrWhiteSpace(requestedFileName) || requestedFileName.Length > 260)
            return BadRequest("The version file name is required and cannot exceed 260 characters.");

        var extension = Path.GetExtension(requestedFileName);
        if (!AllowedVersionExtensions.Contains(extension))
            return BadRequest("The selected file type is not supported. Upload a PDF, Office document, CSV, or supported image file.");

        if (string.IsNullOrWhiteSpace(form.ChangeNotes) || form.ChangeNotes.Trim().Length is < 3 or > 1000)
            return BadRequest("Change notes are required and must be between 3 and 1,000 characters.");

        await using var stream = form.File.OpenReadStream();
        var upload = await _storageService.UploadAsync(new DocumentStorageUploadRequest
        {
            TenantId = item.TenantId,
            FileName = originalFileName,
            ContentType = form.File.ContentType,
            Content = stream
        }, cancellationToken);

        Guid versionId;
        try
        {
            versionId = await _service.CreateVersionAsync(new CreateDocumentVersionRequest
            {
                TenantId = item.TenantId,
                DocumentId = id,
                FileName = requestedFileName,
                StoragePath = upload.StoragePath,
                ContentType = upload.ContentType ?? form.File.ContentType,
                FileSizeBytes = upload.FileSizeBytes,
                ChangeNotes = form.ChangeNotes.Trim(),
                CreatedByUserId = GetCurrentUserId()
            }, cancellationToken);
        }
        catch
        {
            await _storageService.DeleteAsync(upload.StoragePath, cancellationToken);
            throw;
        }
        await _service.LogAccessAsync(item.TenantId, id, GetCurrentUserId(), null, "UploadVersion", HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return Ok(versionId);
    }

    // ── Secure sharing ───────────────────────────────────────

    [HttpGet("{id:guid}/share-links")]
    public async Task<IActionResult> GetShareLinks(Guid id, CancellationToken cancellationToken)
    {
        if (await CheckDocumentAccessAsync(id, cancellationToken, "DMS.DOCUMENTS.SHARE", "DMS.DOCUMENTS.MANAGE") is { } denied) return denied;
        return Ok(await _service.GetShareLinksAsync(id, cancellationToken));
    }

    [HttpPost("share-links")]
    public async Task<IActionResult> CreateShareLink([FromBody] CreateDocumentShareLinkRequest request, CancellationToken cancellationToken)
    {
        if (!HasDocumentAccess(request.TenantId, "DMS.DOCUMENTS.SHARE", "DMS.DOCUMENTS.MANAGE")) return Forbid();
        if (await CheckDocumentAccessAsync(request.DocumentId, cancellationToken, "DMS.DOCUMENTS.SHARE", "DMS.DOCUMENTS.MANAGE") is { } denied) return denied;
        if (GetCurrentUserId() is not Guid actor) return Forbid();
        if (request.ExpiresDateUtc <= DateTime.UtcNow || request.MaxAccessCount is <= 0 || (request.RequiresPin && string.IsNullOrWhiteSpace(request.Pin)))
            return BadRequest("Specify a future expiry, a positive access limit if set, and a PIN when required.");
        request.CreatedByUserId = actor;
        return Ok(await _service.CreateShareLinkAsync(request, cancellationToken));
    }

    [HttpPost("share-links/{shareLinkId:guid}/revoke")]
    public async Task<IActionResult> RevokeShareLink(Guid shareLinkId, CancellationToken cancellationToken)
    {
        if (AuthenticatedRequestContext.GetTenantId(User) is not Guid tenantId || tenantId == Guid.Empty
            || !HasDocumentAccess(tenantId, "DMS.DOCUMENTS.SHARE", "DMS.DOCUMENTS.MANAGE")) return Forbid();
        return await _service.RevokeShareLinkAsync(tenantId, shareLinkId, cancellationToken) ? NoContent() : NotFound();
    }

    // ── Audit / access log ───────────────────────────────────

    [HttpGet("{id:guid}/access-log")]
    public async Task<IActionResult> GetAccessLog(Guid id, [FromQuery] int top = 50, CancellationToken cancellationToken = default)
    {
        if (await CheckDocumentAccessAsync(id, cancellationToken, "DMS.DOCUMENTS.AUDIT_READ") is { } denied) return denied;
        return Ok(await _service.GetAccessLogAsync(id, Math.Clamp(top, 1, 250), cancellationToken));
    }

    [HttpGet("by-entity")]
    public async Task<IActionResult> GetByEntity([FromQuery] Guid tenantId, [FromQuery] string entityName, [FromQuery] Guid entityId, CancellationToken cancellationToken)
        => Ok(await _service.GetByEntityAsync(tenantId, entityName, entityId, cancellationToken));

    [HttpPut("rename")]
    public async Task<IActionResult> Rename([FromBody] RenameDocumentRequest request, CancellationToken cancellationToken)
    {
        if (await CheckDocumentAccessAsync(request.DocumentId, cancellationToken, "DMS.DOCUMENTS.UPDATE", "DMS.DOCUMENTS.MANAGE") is { } denied) return denied;
        request.ModifiedByUserId = GetCurrentUserId();
        await _service.RenameAsync(request, cancellationToken);
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, [FromQuery] Guid? deletedByUserId, CancellationToken cancellationToken)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        if (item is null) return NotFound();
        if (!HasDocumentAccess(item.TenantId, "DMS.DOCUMENTS.DELETE")) return Forbid();
        await _service.DeleteAsync(new DeleteDocumentRequest { DocumentId = id, DeletedByUserId = GetCurrentUserId() }, cancellationToken);
        await _storageService.DeleteAsync(item.StoragePath, cancellationToken);

        return NoContent();
    }

    private async Task<IActionResult?> CheckDocumentAccessAsync(Guid id, CancellationToken cancellationToken, params string[] permissions)
    {
        var item = await _service.GetByIdAsync(id, cancellationToken);
        if (item is null) return NotFound();
        return HasDocumentAccess(item.TenantId, permissions) ? null : Forbid();
    }

    private bool HasDocumentAccess(Guid tenantId, params string[] permissions)
        => AuthenticatedRequestContext.GetTenantId(User) == tenantId
            && (User.IsInRole("SYSTEM_ADMIN") || User.IsInRole("TENANT_ADMIN")
                || permissions.Any(permission => User.HasClaim("permission", permission)));

    private Guid? GetCurrentUserId()
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub") ?? User.FindFirstValue("userId");
        return Guid.TryParse(value, out var userId) ? userId : null;
    }

    private bool CanViewDocument(Guid tenantId)
        => AuthenticatedRequestContext.GetTenantId(User) == tenantId
            && (User.HasClaim("permission", "DMS.POLICY_DOCUMENTS.READ")
                || User.HasClaim("permission", "POLICY_VIEW")
                || User.HasClaim("permission", "NAV_ALL")
                || User.IsInRole("SYSTEM_ADMIN")
                || User.IsInRole("TENANT_ADMIN"));
}

public sealed class UploadDocumentForm
{
    public Guid TenantId { get; set; }
    public string DocumentTypeCode { get; set; } = string.Empty;
    public string CategoryCode { get; set; } = "Other";
    public string? FileName { get; set; }
    public string? EntityName { get; set; }
    public Guid? EntityId { get; set; }
    public string? Description { get; set; }
    public string? Tags { get; set; }
    public DateOnly? RetentionDate { get; set; }
    public string? UploadedByName { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public IFormFile? File { get; set; }
}

public sealed class UploadDocumentVersionForm
{
    public string? FileName { get; set; }
    public string? ChangeNotes { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public IFormFile? File { get; set; }
}
