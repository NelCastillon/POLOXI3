using Legal.Application.Features.Intelligence;
using Legal.Application.Features.Intelligence.Decision;
using Legal.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Legal.Web.Components.Shared;

public partial class EvidenceReviewWorkspace
{
    [Parameter] public Guid MatterId { get; set; }
    [Parameter] public IReadOnlyList<PoloxiEvidenceDto> RunEvidence { get; set; } = [];
    [Inject] public ApiClient Api { get; set; } = default!;
    [Inject] public IJSRuntime JS { get; set; } = default!;
    private EvidenceWorkspaceDto? _data;
    private Guid _loadedMatter;
    private string? _loadError, _message, _filter, _preview;
    private bool _busy, _showForm;
    private string _view = "", _search = "", _formKind = "", _mobilePane = "list";
    private LegalDocumentDto? _document, _compareDocument;
    private LegalDocumentVersionDto? _version, _compareVersion;
    private LegalDocumentPassageDto? _passage, _comparePassage;
    private IReadOnlyList<LegalDocumentPassageDto> _passages = [];
    private LegalEvidenceGraphPropositionDto? _issue;
    private EvidenceSearchResult? _results;
    private EvidenceAnalysisResult? _analysis;
    private readonly HashSet<Guid> _analysisPassages = [];
    private string _question = "";
    private EvidencePassageReviewDto? _review;
    private EvidenceDocumentReviewRequest _docForm = new();
    private EvidencePassageReviewRequest _linkForm = new();
    private EvidenceTaskRequest _taskForm = new();
    private EvidenceChronologyRequest _eventForm = new();
    private EvidenceSavedViewRequest _viewForm = new();
    private EvidencePacketRequest _packetForm = new();
    private EvidencePacketItemRequest _itemForm = new();
    private Guid? _packetId;
    private EvidencePacketItemDto? _remove;
    private string _sourceType = "";
    private string? _custodian, _production, _batesStart, _batesEnd;
    private string PositionKey => $"evidence-workspace:{MatterId}";
    private IEnumerable<EvidenceWorkspaceOption> Options(string category) => _data is null ? [] : _data.Options.Where(o => o.CategoryCode == category).OrderBy(o => o.SortOrder);
    private string Default(string category) => Options(category).FirstOrDefault(o => o.IsDefault)?.Code ?? Options(category).FirstOrDefault()?.Code ?? "";
    private string Label(string category, string? code) => Options(category).FirstOrDefault(o => o.Code == code)?.Name ?? code ?? "Not recorded";
    private EvidencePacketDto? Packet => _data?.Packets.FirstOrDefault(p => p.PacketId == _packetId);
    private EvidenceDocumentReviewDto? DocumentReview => _data?.DocumentReviews.FirstOrDefault(r => r.LegalDocumentId == _document?.LegalDocumentId);
    private IEnumerable<EvidencePassageReviewDto> DocumentLinks => _data?.PassageReviews.Where(r => r.LegalDocumentId == _document?.LegalDocumentId) ?? [];
    private IEnumerable<LegalDocumentDto> Documents => _data?.Documents.Where(d => Matches(d.FileName + " " + _data.DocumentReviews.FirstOrDefault(r => r.LegalDocumentId == d.LegalDocumentId)?.Review.Summary) && (_filter is null || FilterDocuments(_filter).Contains(d.LegalDocumentId))) ?? [];
    private bool Matches(string? text) => string.IsNullOrWhiteSpace(_search) || (text?.Contains(_search, StringComparison.OrdinalIgnoreCase) ?? false);
    private IEnumerable<LegalEvidenceGraphPropositionDto> Issues => _data?.Graph.Propositions.Where(p => Matches(p.PropositionText) && (_filter != "GAP" || IsGap(p)) && (_filter != "CONFLICT" || IsConflict(p))) ?? [];
    private bool IsGap(LegalEvidenceGraphPropositionDto p) => p.IsDecisionAuthoritative && !p.Support.Any(s => s.RelationshipTypeCode == LegalDocumentRelationshipTypes.Supports) || (_data?.PassageReviews.Any(r => r.Review.LegalFactPropositionId == p.LegalFactPropositionId && !string.IsNullOrWhiteSpace(r.Review.ProofGap)) ?? false);
    private bool IsConflict(LegalEvidenceGraphPropositionDto p) => p.IsDecisionAuthoritative && p.Support.Any(s => s.RelationshipTypeCode == LegalDocumentRelationshipTypes.Contradicts) || (_data?.PassageReviews.Any(r => r.Review.LegalFactPropositionId == p.LegalFactPropositionId && r.Review.IsMaterial && r.Review.RelationshipCode == LegalDocumentRelationshipTypes.Contradicts) ?? false);
    private HashSet<Guid> FilterDocuments(string code)
    {
        if (_data is null) return [];
        var links = _data.PassageReviews;
        return code switch
        {
            "REVIEW" => _data.Documents.Where(d => !_data.DocumentReviews.Any(r => r.LegalDocumentId == d.LegalDocumentId && r.Review.ReviewCode == "REVIEWED") || links.Any(r => r.LegalDocumentId == d.LegalDocumentId && r.Review.ReviewCode == "PROPOSED")).Select(d => d.LegalDocumentId).ToHashSet(),
            "QUALITY" => _data.Documents.Where(d => d.StatusCode == LegalDocumentProcessingStates.Failed || d.Versions.Any(v => v.ProcessingStatusCode == LegalDocumentProcessingStates.Failed) || _data.DocumentReviews.Any(r => r.LegalDocumentId == d.LegalDocumentId && r.Review.QualityCode != "NONE")).Select(d => d.LegalDocumentId).ToHashSet(),
            "CONFLICT" => links.Where(r => r.Review.IsMaterial && r.Review.RelationshipCode == LegalDocumentRelationshipTypes.Contradicts).Select(r => r.LegalDocumentId).Concat(_data.Graph.Propositions.Where(IsConflict).SelectMany(p => p.Support).Where(s => s.RelationshipTypeCode == LegalDocumentRelationshipTypes.Contradicts).SelectMany(s => _data.Graph.Evidence.Where(e => e.LegalEvidenceItemId == s.LegalEvidenceItemId).Select(e => e.LegalDocumentId))).ToHashSet(),
            "GAP" => links.Where(r => !string.IsNullOrWhiteSpace(r.Review.ProofGap)).Select(r => r.LegalDocumentId).ToHashSet(),
            _ => _data.Documents.Select(d => d.LegalDocumentId).ToHashSet()
        };
    }
    private int Count(string code) => code switch { "GAP" => _data?.Graph.Propositions.Count(IsGap) + (_data?.PassageReviews.Count(r => r.Review.LegalFactPropositionId is null && !string.IsNullOrWhiteSpace(r.Review.ProofGap)) ?? 0) ?? 0, "CONFLICT" => _data?.Graph.Propositions.Count(IsConflict) + (_data?.PassageReviews.Count(r => r.Review.LegalFactPropositionId is null && r.Review.IsMaterial && r.Review.RelationshipCode == LegalDocumentRelationshipTypes.Contradicts) ?? 0) ?? 0, _ => FilterDocuments(code).Count };
    protected override async Task OnParametersSetAsync()
    {
        if (MatterId == Guid.Empty || MatterId == _loadedMatter) return;
        _loadedMatter = MatterId;
        _data = null; _document = null; _version = null; _passage = null; _issue = null;
        _compareDocument = null; _compareVersion = null; _comparePassage = null;
        _preview = null; _results = null; _review = null; _packetId = null; _remove = null; _showForm = false;
        _analysis = null; _analysisPassages.Clear(); _question = "";
        _view = ""; _search = ""; _filter = null;
        await LoadAsync();
        try
        {
            var module = await JS.InvokeAsync<IJSObjectReference>("import", "./js/evidence-workspace.js");
            var state = await module.InvokeAsync<WorkspacePosition?>("loadPosition", PositionKey);
            await module.DisposeAsync();
            if (state is not null && Options("VIEW").Any(o => o.Code == state.View))
            {
                _view = state.View; _search = state.Search; _filter = Options("FILTER").Any(o => o.Code == state.Filter) ? state.Filter : null;
                if (state.DocumentId is { } id && _data?.Documents.FirstOrDefault(d => d.LegalDocumentId == id) is { } document) await SelectDocumentAsync(document);
            }
        }
        catch (InvalidOperationException) { /* Browser state is unavailable during prerender; database saved views remain available. */ }
        catch (Exception ex) { _message = $"Saved browser position could not be restored: {ex.Message}"; }
    }
    private void ToggleAnalysisPassage(Guid id)
    {
        if (!_analysisPassages.Remove(id))
        {
            if (_analysisPassages.Count >= 20) { _message = "Select at most 20 passages for one analysis."; return; }
            _analysisPassages.Add(id);
        }
        _analysis = null;
    }
    private async Task AnalyzeAsync()
    {
        _analysis = null;
        await RunAsync(async () => _analysis = await Api.AnalyzeEvidenceWorkspaceAsync(MatterId, new(_question, _analysisPassages.ToArray())), null);
    }
    private async Task OpenAnalysisSourceAsync(EvidenceAnalysisSource source)
    {
        if (_data?.Documents.FirstOrDefault(d => d.Versions.Any(v => v.LegalDocumentVersionId == source.VersionId)) is { } document)
            await SelectDocumentAsync(document, source.VersionId, source.PassageId);
    }
    private async Task LoadAsync()
    {
        _busy = true; _loadError = null;
        try
        {
            _data = await Api.GetEvidenceWorkspaceAsync(MatterId);
            if (string.IsNullOrEmpty(_view)) _view = Default("VIEW");
            if (string.IsNullOrEmpty(_sourceType)) _sourceType = Default("SOURCE_TYPE");
            if (_document is not null)
            {
                _document = _data.Documents.FirstOrDefault(d => d.LegalDocumentId == _document.LegalDocumentId);
                if (_document is null) { _version = null; _passage = null; _passages = []; }
            }
            if (_compareDocument is not null && !_data.Documents.Any(d => d.LegalDocumentId == _compareDocument.LegalDocumentId))
            { _compareDocument = null; _compareVersion = null; _comparePassage = null; }
            _preview = null;
            if (_review is not null) _review = _data.PassageReviews.FirstOrDefault(r => r.PassageReviewId == _review.PassageReviewId);
            _packetId ??= _data.Packets.FirstOrDefault()?.PacketId;
        }
        catch (Exception ex) { _loadError = $"Evidence load failed: {ex.Message}"; }
        finally { _busy = false; }
    }
    private async Task RememberAsync()
    {
        try
        {
            var module = await JS.InvokeAsync<IJSObjectReference>("import", "./js/evidence-workspace.js");
            await module.InvokeVoidAsync("savePosition", PositionKey, new WorkspacePosition(_view, _search, _filter, _document?.LegalDocumentId));
            await module.DisposeAsync();
        }
        catch (Exception ex) { _message = $"Browser position save failed: {ex.Message}"; }
    }
    private async Task SetViewAsync(string view) { _view = view; _filter = view == "REVIEW" ? "REVIEW" : null; _results = null; await RememberAsync(); }
    private async Task SetFilterAsync(string code) { _filter = _filter == code ? null : code; if (code is "GAP" or "CONFLICT") _view = "CONFLICT"; await RememberAsync(); }
    private async Task SelectDocumentAsync(LegalDocumentDto document, Guid? versionId = null, Guid? passageId = null)
    {
        _document = document; _version = versionId is { } id ? document.Versions.FirstOrDefault(v => v.LegalDocumentVersionId == id) : document.Versions.OrderByDescending(v => v.VersionNumber).FirstOrDefault();
        _passage = null; _passages = []; _review = null; _mobilePane = "source";
        if (_version is not null)
        {
            try { _passages = await Api.GetEvidenceWorkspacePassagesAsync(MatterId, _version.LegalDocumentVersionId); _passage = _passages.FirstOrDefault(p => p.LegalDocumentPassageId == passageId) ?? _passages.FirstOrDefault(); }
            catch (Exception ex) { _loadError = $"Source passages failed: {ex.Message}"; }
        }
        await RememberAsync();
    }
    private async Task SelectEvidenceAsync(LegalEvidenceGraphItemDto evidence)
    {
        if (_data?.Documents.FirstOrDefault(d => d.LegalDocumentId == evidence.LegalDocumentId) is { } document) await SelectDocumentAsync(document, evidence.LegalDocumentVersionId, evidence.LegalDocumentPassageId);
    }
    private async Task SelectRunAsync(PoloxiEvidenceDto evidence)
    {
        if (_data?.Documents.FirstOrDefault(d => d.Versions.Any(v => v.LegalDocumentVersionId == evidence.LegalDocumentVersionId)) is { } document) await SelectDocumentAsync(document, evidence.LegalDocumentVersionId);
        else _message = "This run item has no available corpus source version. Its excerpt remains visible; no source locator is inferred.";
    }
    private async Task SelectReviewAsync(EvidencePassageReviewDto review)
    {
        if (_data?.Documents.FirstOrDefault(d => d.LegalDocumentId == review.LegalDocumentId) is { } document) await SelectDocumentAsync(document, review.Review.LegalDocumentVersionId, review.Review.LegalDocumentPassageId);
        _review = review;
    }
    private async Task SearchAsync(int page = 1)
    {
        if (string.IsNullOrWhiteSpace(_search)) { _results = null; return; }
        await RunAsync(async () => { _results = await Api.SearchEvidenceWorkspaceAsync(MatterId, new(_search, _filter is null ? null : FilterDocuments(_filter).ToArray(), page)); await RememberAsync(); }, null);
    }
    private async Task OpenHitAsync(EvidenceSearchHit hit)
    {
        if (_data?.Documents.FirstOrDefault(d => d.LegalDocumentId == hit.LegalDocumentId) is { } document) await SelectDocumentAsync(document, hit.LegalDocumentVersionId, hit.LegalDocumentPassageId);
    }
    private async Task VersionChangedAsync(ChangeEventArgs args)
    {
        if (_document is not null && Guid.TryParse(args.Value?.ToString(), out var id)) await SelectDocumentAsync(_document, id);
    }
    private void PassageChanged(ChangeEventArgs args) { if (Guid.TryParse(args.Value?.ToString(), out var id)) _passage = _passages.FirstOrDefault(p => p.LegalDocumentPassageId == id); }
    private void PinComparison() { _compareDocument = _document; _compareVersion = _version; _comparePassage = _passage; _message = "First source pinned. Select a second record or issue passage to compare."; }
    private void OpenDocumentForm() { _docForm = DocumentReview?.Review with { } ?? new() { ReviewCode = Default("DOCUMENT_REVIEW"), QualityCode = Default("QUALITY") }; Open("document"); }
    private void Open(string kind) { _formKind = kind; _showForm = true; _message = null; }
    private void OpenLink(EvidenceSourceViewer.TextSelection selection)
    {
        if (_passage is null) return;
        _linkForm = new() { LegalDocumentVersionId = _passage.LegalDocumentVersionId, LegalDocumentPassageId = _passage.LegalDocumentPassageId, StartOffset = selection.Start, EndOffset = selection.End, QuotedText = selection.Quote, LegalFactPropositionId = _issue?.LegalFactPropositionId, RelationshipCode = Default("RELATIONSHIP"), ReviewCode = Default("LINK_REVIEW") };
        Open("link");
    }
    private void EditLink() { if (_review is not null) { _linkForm = _review.Review with { }; _linkForm.PassageReviewId = _review.PassageReviewId; Open("link"); } }
    private void OpenTask(EvidencePassageReviewDto? review = null, LegalEvidenceGraphPropositionDto? issue = null)
    {
        _taskForm = new() { PassageReviewId = review?.PassageReviewId, LegalFactPropositionId = issue?.LegalFactPropositionId ?? review?.Review.LegalFactPropositionId, Detail = review?.Review.ProofGap, RequiredAction = review?.Review.NextAction, StatusCode = Default("TASK_STATUS"), PriorityCode = Default("TASK_PRIORITY") };
        Open("task");
    }
    private void OpenEvent() { if (_review is not null) { _eventForm = new() { PassageReviewId = _review.PassageReviewId, DocumentDateUtc = DocumentReview?.Review.DocumentDateUtc }; Open("event"); } }
    private void OpenView() { _viewForm = new() { ViewCode = _view, SearchTerm = _search, FilterCode = _filter, SelectedDocumentId = _document?.LegalDocumentId }; Open("view"); }
    private async Task RestoreViewAsync(ChangeEventArgs args)
    {
        if (Guid.TryParse(args.Value?.ToString(), out var id) && _data?.SavedViews.FirstOrDefault(v => v.SavedViewId == id) is { } view)
        {
            _view = view.ViewCode; _search = view.SearchTerm ?? ""; _filter = view.FilterCode;
            if (_data.Documents.FirstOrDefault(d => d.LegalDocumentId == view.SelectedDocumentId) is { } document) await SelectDocumentAsync(document);
            await RememberAsync();
        }
    }
    private void OpenPacket() { _packetForm = new() { PacketTypeCode = Default("PACKET_TYPE") }; Open("packet"); }
    private void OpenItem() { if (_review is not null && Packet is not null) { _itemForm = new() { PassageReviewId = _review.PassageReviewId, SortOrder = Packet.Items.Count }; Open("item"); } }
    private async Task SaveAsync()
    {
        await RunAsync(async () =>
        {
            switch (_formKind)
            {
                case "document" when _document is not null: await Api.SaveEvidenceDocumentReviewAsync(MatterId, _document.LegalDocumentId, _docForm); break;
                case "link": await Api.SaveEvidencePassageReviewAsync(MatterId, _linkForm); break;
                case "task": await Api.SaveEvidenceTaskAsync(MatterId, _taskForm); break;
                case "event": await Api.SaveEvidenceChronologyAsync(MatterId, _eventForm); break;
                case "view": await Api.SaveEvidenceViewAsync(MatterId, _viewForm); break;
                case "packet": _packetId = await Api.CreateEvidencePacketAsync(MatterId, _packetForm); break;
                case "item" when _packetId is { } packet: await Api.AddEvidencePacketItemAsync(MatterId, packet, _itemForm); break;
                default: throw new InvalidOperationException("The form source is no longer available.");
            }
            _showForm = false; await LoadAsync();
        }, "Saved. Human review does not change admission or scoring.");
    }
    private async Task RunAsync(Func<Task> action, string? success)
    {
        _busy = true; _message = null;
        try { await action(); _message = success; }
        catch (Exception ex) { _message = $"Evidence action failed: {ex.Message}"; }
        finally { _busy = false; }
    }
    private async Task PreviewAsync() { if (_packetId is { } id) await RunAsync(async () => _preview = await Api.PreviewEvidencePacketAsync(MatterId, id), null); }
    private async Task ExportAsync()
    {
        if (_packetId is not { } id || Packet is null) return;
        await RunAsync(async () => { var bytes = await Api.ExportEvidencePacketAsync(MatterId, id); var module = await JS.InvokeAsync<IJSObjectReference>("import", "./js/evidence-workspace.js"); await module.InvokeVoidAsync("download", $"evidence-packet-{id}.html", bytes, "text/html"); await module.DisposeAsync(); }, "Reviewed packet exported with source citations.");
    }
    private async Task RemoveAsync()
    {
        if (_remove is null || _packetId is not { } id) return;
        await RunAsync(async () => { await Api.RemoveEvidencePacketItemAsync(MatterId, id, _remove.PacketItemId); _remove = null; _preview = null; await LoadAsync(); }, "Excerpt removed from packet; source and review history preserved.");
    }
    private async Task UploadAsync(Microsoft.AspNetCore.Components.Forms.InputFileChangeEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(_sourceType)) { _message = "Load source-type configuration before uploading."; return; }
        await RunAsync(async () =>
        {
            foreach (var file in args.GetMultipleFiles(20))
            {
                await Api.UploadLegalMatterDocumentAsync(MatterId, file, null, null, source: new EvidenceSourceDescriptor { SourceTypeCode = _sourceType, Custodian = _custodian, ProductionId = _production, BatesStart = _batesStart, BatesEnd = _batesEnd });
            }
            await LoadAsync(); _view = "REVIEW"; _filter = "REVIEW";
        }, "Sources received. Review new records and affected issues; no automated decision was requested.");
    }
    private sealed record WorkspacePosition(string View, string Search, string? Filter, Guid? DocumentId);
}
