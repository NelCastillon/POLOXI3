using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text;

namespace Legal.Application.Features.Intelligence.Decision;

public sealed record EvidenceWorkspaceOption(string CategoryCode, string Code, string Name, string? Description, string? Icon, int SortOrder, bool IsDefault);
public sealed record EvidenceWorkspaceMember(Guid UserId, string Name);

public abstract record EvidenceWorkspaceAuditFields
{
    public Guid TenantId { get; init; }
    public DateTime CreatedDateUtc { get; init; }
    public Guid? CreatedByUserId { get; init; }
    public DateTime? ModifiedDateUtc { get; init; }
    public Guid? ModifiedByUserId { get; init; }
    public bool IsDeleted { get; init; }
}

public record EvidenceDocumentReviewRequest
{
    [StringLength(500)] public string? Title { get; set; }
    [StringLength(4000)] public string? Summary { get; set; }
    [StringLength(300)] public string? SourceName { get; set; }
    [StringLength(300)] public string? AuthorName { get; set; }
    [StringLength(300)] public string? SenderName { get; set; }
    [StringLength(300)] public string? RecipientName { get; set; }
    public DateTime? DocumentDateUtc { get; set; }
    public DateTime? ReceivedDateUtc { get; set; }
    [Required, StringLength(60)] public string ReviewCode { get; set; } = string.Empty;
    [Required, StringLength(60)] public string QualityCode { get; set; } = string.Empty;
    public Guid? AssignedToUserId { get; set; }
    public bool IsConfidential { get; set; }
    public bool IsPotentialPrivilege { get; set; }
    public bool IsWorkProduct { get; set; }
    public bool NeedsRedaction { get; set; }
    public bool IsRestricted { get; set; }
    public bool AllowExport { get; set; }
    [StringLength(4000)] public string? FoundationNotes { get; set; }
    [StringLength(4000)] public string? ObjectionNotes { get; set; }
    [StringLength(4000)] public string? StipulationNotes { get; set; }
    public byte[]? RowVersion { get; set; }
}

public sealed record EvidenceDocumentReviewDto : EvidenceWorkspaceAuditFields
{
    public Guid LegalDocumentId { get; init; }
    public Guid DecisionMatterId { get; init; }
    public EvidenceDocumentReviewRequest Review { get; init; } = new();
}

public record EvidencePassageReviewRequest : IValidatableObject
{
    public Guid? PassageReviewId { get; set; }
    public Guid LegalDocumentVersionId { get; set; }
    public Guid LegalDocumentPassageId { get; set; }
    public Guid? LegalFactPropositionId { get; set; }
    public Guid? LegalEvidenceItemId { get; set; }
    [Range(0, int.MaxValue)] public int StartOffset { get; set; }
    [Range(1, int.MaxValue)] public int EndOffset { get; set; }
    [Required, StringLength(100000)] public string QuotedText { get; set; } = string.Empty;
    [Required, StringLength(60)] public string RelationshipCode { get; set; } = string.Empty;
    [Required, StringLength(60)] public string ReviewCode { get; set; } = string.Empty;
    [StringLength(160)] public string? IssueCode { get; set; }
    [StringLength(300)] public string? AttributedTo { get; set; }
    [StringLength(300)] public string? RecordedBy { get; set; }
    [StringLength(4000)] public string? Assessment { get; set; }
    [StringLength(4000)] public string? ProofGap { get; set; }
    [StringLength(4000)] public string? NextAction { get; set; }
    [StringLength(4000)] public string? CorrectedText { get; set; }
    public bool IsMaterial { get; set; }
    public byte[]? RowVersion { get; set; }
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (LegalDocumentVersionId == Guid.Empty || LegalDocumentPassageId == Guid.Empty)
            yield return new("A real source version and passage are required.");
        if (EndOffset <= StartOffset)
            yield return new("The excerpt must have a nonempty forward source span.", [nameof(EndOffset)]);
        if (EndOffset - StartOffset != QuotedText.Length)
            yield return new("Excerpt text and source offsets must agree.", [nameof(QuotedText)]);
    }
}

public sealed record EvidencePassageReviewDto : EvidenceWorkspaceAuditFields
{
    public Guid PassageReviewId { get; init; }
    public Guid DecisionMatterId { get; init; }
    public Guid LegalDocumentId { get; init; }
    public string FileName { get; init; } = string.Empty;
    public int VersionNumber { get; init; }
    public int? PageNumber { get; init; }
    public string? SectionPath { get; init; }
    public decimal? ExtractionConfidence { get; init; }
    public string? ExtractionMethodCode { get; init; }
    public string SourceVersionHash { get; init; } = string.Empty;
    public Guid ReviewedByUserId { get; init; }
    public DateTime ReviewedDateUtc { get; init; }
    public EvidencePassageReviewRequest Review { get; init; } = new();
}

public record EvidenceChronologyRequest
{
    public Guid PassageReviewId { get; set; }
    [Required, StringLength(400)] public string Title { get; set; } = string.Empty;
    [Required] public DateTime? EventDateUtc { get; set; }
    public DateTime? DocumentDateUtc { get; set; }
    public bool IsDateDisputed { get; set; }
    [StringLength(4000)] public string? Accounts { get; set; }
}
public sealed record EvidenceChronologyDto(Guid EventId, Guid PassageReviewId, string Title, DateTime EventDateUtc, DateTime? DocumentDateUtc, bool IsDateDisputed, string? Accounts);

public record EvidenceTaskRequest
{
    public Guid? DecisionReviewTaskId { get; set; }
    public Guid? PassageReviewId { get; set; }
    public Guid? LegalFactPropositionId { get; set; }
    [Required, StringLength(400)] public string Title { get; set; } = string.Empty;
    [StringLength(4000)] public string? Detail { get; set; }
    [StringLength(4000)] public string? RequiredAction { get; set; }
    [Required] public Guid? AssignedToUserId { get; set; }
    [Required] public DateTime? DueDateUtc { get; set; }
    [Required, StringLength(60)] public string StatusCode { get; set; } = string.Empty;
    [Required, StringLength(60)] public string PriorityCode { get; set; } = string.Empty;
}
public sealed record EvidenceTaskDto(Guid DecisionReviewTaskId, Guid? PassageReviewId, Guid? LegalFactPropositionId, string Title, string? Detail, string? RequiredAction, Guid? AssignedToUserId, DateTime? DueDateUtc, string StatusCode, string PriorityCode);

public record EvidenceSavedViewRequest
{
    [Required, StringLength(160)] public string Name { get; set; } = string.Empty;
    [Required, StringLength(60)] public string ViewCode { get; set; } = string.Empty;
    [StringLength(500)] public string? SearchTerm { get; set; }
    [StringLength(60)] public string? FilterCode { get; set; }
    public Guid? SelectedDocumentId { get; set; }
}
public sealed record EvidenceSavedViewDto(Guid SavedViewId, string Name, string ViewCode, string? SearchTerm, string? FilterCode, Guid? SelectedDocumentId);

public record EvidencePacketRequest
{
    [Required, StringLength(300)] public string Title { get; set; } = string.Empty;
    [Required, StringLength(60)] public string PacketTypeCode { get; set; } = string.Empty;
    [StringLength(300)] public string? SubjectName { get; set; }
}
public record EvidencePacketItemRequest
{
    public Guid PassageReviewId { get; set; }
    [StringLength(100)] public string? ExhibitLabel { get; set; }
    [Range(0, int.MaxValue)] public int SortOrder { get; set; }
    [StringLength(4000)] public string? Notes { get; set; }
}
public sealed record EvidencePacketItemDto(Guid PacketItemId, Guid PassageReviewId, string? ExhibitLabel, int SortOrder, string? Notes);
public sealed record EvidencePacketDto(Guid PacketId, string Title, string PacketTypeCode, string? SubjectName, IReadOnlyList<EvidencePacketItemDto> Items);
public sealed record EvidenceReviewAuditDto(Guid AuditId, Guid EntityId, string ActionCode, string DetailJson, Guid CreatedByUserId, DateTime CreatedDateUtc);
public sealed record EvidenceSearchRequest(
    [Required, StringLength(500)] string SearchTerm,
    IReadOnlyList<Guid>? DocumentIds = null,
    [Range(1, int.MaxValue)] int PageNumber = 1,
    [Range(1, 100)] int PageSize = 50) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(SearchTerm) || SearchTerm.Length > 500)
            yield return new ValidationResult("Enter a search term of at most 500 characters.", [nameof(SearchTerm)]);
        if (PageNumber < 1)
            yield return new ValidationResult("Page number must be at least 1.", [nameof(PageNumber)]);
        if (PageSize is < 1 or > 100)
            yield return new ValidationResult("Page size must be between 1 and 100.", [nameof(PageSize)]);
        if (DocumentIds?.Any(id => id == Guid.Empty) == true)
            yield return new ValidationResult("Search scope must contain valid document identifiers.", [nameof(DocumentIds)]);
    }
}
public sealed record EvidenceSearchHit(Guid LegalDocumentId, Guid LegalDocumentVersionId, Guid LegalDocumentPassageId, string FileName, int? PageNumber, string? SectionPath, string PassageText, string MatchKind);
public sealed record EvidenceSearchResult(int TotalCount, int PageNumber, int PageSize, int DocumentScopeCount, IReadOnlyList<EvidenceSearchHit> Hits);
public sealed record EvidenceWorkspaceDto(
    Guid MatterId,
    IReadOnlyList<EvidenceWorkspaceOption> Options,
    IReadOnlyList<EvidenceWorkspaceMember> Members,
    IReadOnlyList<LegalDocumentDto> Documents,
    IReadOnlyList<LegalEvidenceOccurrenceDto> Occurrences,
    LegalMatterEvidenceGraphDto Graph,
    IReadOnlyList<EvidenceDocumentReviewDto> DocumentReviews,
    IReadOnlyList<EvidencePassageReviewDto> PassageReviews,
    IReadOnlyList<EvidenceChronologyDto> Events,
    IReadOnlyList<EvidenceTaskDto> Tasks,
    IReadOnlyList<EvidenceSavedViewDto> SavedViews,
    IReadOnlyList<EvidencePacketDto> Packets,
    IReadOnlyList<EvidenceReviewAuditDto> Audit);

public static class EvidenceWorkspacePolicy
{
    public static bool IsExactExcerpt(string source, int start, int end, string quote)
        => start >= 0 && end > start && end <= source.Length
           && string.Equals(source[start..end], quote, StringComparison.Ordinal);

    public static bool CanRead(EvidenceDocumentReviewRequest? handling, Guid actor, Guid? creator, bool canReadRestricted)
        => handling is null || !handling.IsRestricted || canReadRestricted || creator == actor || handling.AssignedToUserId == actor;

    public static bool CanExport(EvidenceDocumentReviewRequest? handling)
        => handling is { AllowExport: true, NeedsRedaction: false, IsPotentialPrivilege: false };

    public static string Citation(EvidencePassageReviewDto source, string? bates = null)
        => $"{source.FileName}, v{source.VersionNumber}{(source.PageNumber is { } page ? $", PDF p. {page}" : string.Empty)}{(string.IsNullOrWhiteSpace(bates) ? string.Empty : $", Bates {bates}")}{(string.IsNullOrWhiteSpace(source.SectionPath) ? string.Empty : $", {source.SectionPath}")}";

    public static string RenderPacket(EvidencePacketDto packet, IReadOnlyDictionary<Guid, EvidencePassageReviewDto> sources)
    {
        static string H(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
        var html = new StringBuilder("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>")
            .Append(H(packet.Title)).Append("</title><style>body{font:16px/1.6 system-ui;margin:3rem;color:#172033}article{break-inside:avoid;border-top:1px solid #cbd5e1;padding:1rem 0}blockquote{white-space:pre-wrap}small{color:#475569}</style><h1>")
            .Append(H(packet.Title)).Append("</h1><p>").Append(H(packet.SubjectName))
            .Append("</p><p>Reviewed excerpt packet. Original files are not embedded. Human link review is not a finding of admissibility or source authentication.</p>");
        foreach (var item in packet.Items.OrderBy(i => i.SortOrder))
        {
            if (!sources.TryGetValue(item.PassageReviewId, out var source))
                throw new InvalidOperationException("A packet source is unavailable; export stopped.");
            html.Append("<article><h2>").Append(H(item.ExhibitLabel ?? source.Review.IssueCode ?? source.FileName))
                .Append("</h2><p>").Append(H(Citation(source))).Append("</p><blockquote>")
                .Append(H(source.Review.QuotedText)).Append("</blockquote><p>Underlying statement: ")
                .Append(H(source.Review.AttributedTo)).Append(" · Recorded by: ").Append(H(source.Review.RecordedBy))
                .Append("</p><p>Link: ").Append(H(source.Review.RelationshipCode)).Append(" · Review: ")
                .Append(H(source.Review.ReviewCode)).Append("</p><p>Attorney assessment: ")
                .Append(H(source.Review.Assessment)).Append("</p><p>").Append(H(item.Notes))
                .Append("</p><small>Reviewer ").Append(source.ReviewedByUserId).Append(" · ")
                .Append(source.ReviewedDateUtc.ToString("O")).Append(" · Source SHA-256 ")
                .Append(H(source.SourceVersionHash)).Append(" · Passage ").Append(source.Review.LegalDocumentPassageId)
                .Append("</small><p><a href=\"/api/legal_decision/documents/versions/")
                .Append(source.Review.LegalDocumentVersionId).Append("/content\">Open original source (authentication required)</a></p></article>");
        }
        return html.Append("</html>").ToString();
    }
}
