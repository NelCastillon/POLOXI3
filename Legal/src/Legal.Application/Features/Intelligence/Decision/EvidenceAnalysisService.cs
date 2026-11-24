using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Legal.Application.Abstractions.Intelligence;
using Legal.Application.Abstractions.Persistence;

namespace Legal.Application.Features.Intelligence.Decision;

public sealed record EvidenceAnalysisRequest(
    string Question,
    IReadOnlyList<Guid> PassageIds) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (string.IsNullOrWhiteSpace(Question) || Question.Length > 2000)
            yield return new("Enter a question of at most 2000 characters.", [nameof(Question)]);
        if (PassageIds is null || PassageIds.Count is < 1 or > 20 || PassageIds.Any(id => id == Guid.Empty))
            yield return new("Select between 1 and 20 real source passages.", [nameof(PassageIds)]);
    }
}
public sealed record EvidenceAnalysisSource(Guid PassageId, Guid VersionId, string FileName, string Hash, int? PageNumber, string? SectionPath, string Text);
public sealed record EvidenceAnalysisCitation(Guid PassageId, string Quote);
public sealed record EvidenceAnalysisClaim(string Analysis, IReadOnlyList<EvidenceAnalysisCitation> Citations);
public sealed record EvidenceAnalysisResult(IReadOnlyList<EvidenceAnalysisClaim> Claims, IReadOnlyList<string> ReviewQuestions, IReadOnlyList<EvidenceAnalysisSource> Sources, string CorrelationId);

public sealed class EvidenceAnalysisService(IEvidenceWorkspaceRepository repository, ILegalDocumentCorpusRepository corpus, IAiProviderRouter router, IPromptCatalog prompts)
{
    public async Task<EvidenceAnalysisResult> AnalyzeAsync(Guid tenantId, Guid actorId, Guid matterId, EvidenceAnalysisRequest request, bool privileged, CancellationToken token = default)
    {
        Validator.ValidateObject(request, new ValidationContext(request), true);
        var workspace = await repository.GetAsync(tenantId, actorId, matterId, privileged, token);
        var selected = request.PassageIds.ToHashSet();
        var sources = new List<EvidenceAnalysisSource>();
        foreach (var document in workspace.Documents)
        foreach (var version in document.Versions)
        {
            var passages = await corpus.GetDocumentPassagesAsync(tenantId, version.LegalDocumentVersionId, token);
            sources.AddRange(passages.Where(p => selected.Contains(p.LegalDocumentPassageId)).Select(p => new EvidenceAnalysisSource(p.LegalDocumentPassageId, version.LegalDocumentVersionId, document.FileName, version.Sha256Hash, p.PageNumber, p.SectionPath, p.Text)));
        }
        if (sources.Count != selected.Count) throw new UnauthorizedAccessException("A selected passage is unavailable in this matter or access scope.");
        if (sources.Sum(s => (long)s.Text.Length) > 60000) throw new ValidationException("The selected passages exceed the analysis context limit. Select fewer passages; source text is never silently truncated.");
        var prompt = await prompts.GetSystemPromptAsync(tenantId, "EVIDENCE_WORKSPACE_ANALYSIS_V1", token);
        var correlation = Guid.NewGuid().ToString("N");
        var output = await router.GenerateAsync(tenantId, "SEARCH", prompt, JsonSerializer.Serialize(new { request.Question, Sources = sources }), null, correlation,
            new AiExecutionContext("Intelligence", "Legal_Matter", matterId, null, "SOURCE_PASSAGES", matterId, string.Join(",", selected), "Advisory evidence analysis"), cancellationToken: token);
        return ValidateOutput(output.StructuredOutputJson ?? output.Content, sources, correlation);
    }

    public static EvidenceAnalysisResult ValidateOutput(string json, IReadOnlyList<EvidenceAnalysisSource> sources, string correlation)
    {
        AnalysisOutput output;
        try { output = JsonSerializer.Deserialize<AnalysisOutput>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new JsonException("Empty analysis."); }
        catch (JsonException ex) { throw new ValidationException($"The AI response was not a valid attributed analysis: {ex.Message}"); }
        if (output.Claims is null || output.Claims.Count > 30 || output.ReviewQuestions is null || output.ReviewQuestions.Count > 20)
            throw new ValidationException("The AI response exceeded the attributed analysis contract.");
        var index = sources.ToDictionary(s => s.PassageId);
        foreach (var claim in output.Claims)
        {
            if (claim is null || string.IsNullOrWhiteSpace(claim.Analysis) || claim.Analysis.Length > 4000 || claim.Citations is null || claim.Citations.Count is < 1 or > 20)
                throw new ValidationException("Every analysis claim must carry exact source citations.");
            foreach (var cite in claim.Citations)
                if (cite is null || !index.TryGetValue(cite.PassageId, out var source) || string.IsNullOrWhiteSpace(cite.Quote) || !source.Text.Contains(cite.Quote, StringComparison.Ordinal))
                    throw new ValidationException("An AI citation does not match the selected immutable passage. Analysis stopped; admission gates are unchanged.");
        }
        if (output.ReviewQuestions.Any(q => string.IsNullOrWhiteSpace(q) || q.Length > 2000)) throw new ValidationException("Invalid review question returned by AI.");
        return new(output.Claims, output.ReviewQuestions, sources, correlation);
    }
    private sealed record AnalysisOutput(IReadOnlyList<EvidenceAnalysisClaim> Claims, IReadOnlyList<string> ReviewQuestions);
}
