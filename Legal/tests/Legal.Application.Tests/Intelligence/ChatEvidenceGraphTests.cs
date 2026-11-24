using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class ChatEvidenceGraphTests
{
    [Fact]
    public void DocumentTitleRetrievesCoverageAmountWithoutRepeatingTitleInPassage()
    {
        var document = new ChatEvidenceNode("document", "DOCUMENT", Guid.NewGuid(), "{\"Name\":\"Insurance policy coverage declarations\"}");
        var version = new ChatEvidenceNode("version", "VERSION", Guid.NewGuid(), "{\"VersionNumber\":1}");
        var passage = new ChatEvidenceNode("passage", "PASSAGE", Guid.NewGuid(), "{\"Text\":\"Bodily injury: $250,000 each person.\",\"Page\":3}");
        var audit = new ChatEvidenceNode("audit", "AUDIT", Guid.NewGuid(), System.Text.Json.JsonSerializer.Serialize(new { Note = "insurance policy coverage", History = new string('x', 3000) }));
        var graph = new ChatEvidenceGraph(Guid.NewGuid(), Guid.NewGuid(), [audit, document, version, passage],
            [new("document", "version", "HAS_VERSION"), new("version", "passage", "HAS_PASSAGE")]);
        var grounding = graph.Grounding("how much is the insurance policy coverage", 2200);
        Assert.Contains("$250,000 each person", grounding);
        Assert.Contains("HAS_PASSAGE", grounding);
        Assert.Contains("HAS_VERSION", grounding);
        Assert.Contains("Insurance policy coverage declarations", grounding);
        Assert.True(grounding.Length <= 2200);
    }

    [Fact]
    public void ShortPolicyQuestionRetrievesWholeRelevantSourceWithinBudget()
    {
        var policy = new ChatEvidenceNode("policy", "PASSAGE", Guid.NewGuid(), "{\"Text\":\"Policy insurance limit is $100,000 per person.\",\"Page\":7}");
        var unrelated = Enumerable.Range(0, 100).Select(i => new ChatEvidenceNode("other" + i, "PASSAGE", Guid.NewGuid(), System.Text.Json.JsonSerializer.Serialize(new { Text = new string('x', 1000) }))).ToArray();
        var graph = new ChatEvidenceGraph(Guid.NewGuid(), Guid.NewGuid(), [.. unrelated, policy], []);
        var grounding = graph.Grounding("how much is the policy insurance", 3000);
        Assert.True(grounding.Length <= 3000);
        Assert.Contains("$100,000 per person", grounding);
        Assert.Contains("OmittedNodes", grounding);
        Assert.Contains("not an exhaustive record review", grounding);
        using var payload = System.Text.Json.JsonDocument.Parse(grounding[(grounding.IndexOf('\n') + 1)..]);
        Assert.Equal(101, payload.RootElement.GetProperty("TotalNodes").GetInt32());
        Assert.True(payload.RootElement.GetProperty("OmittedNodes").GetInt32() > 0);
        Assert.Equal(101, graph.Nodes.Count);
    }

    [Fact]
    public void RetrievedPassageRetainsRejectedReviewAndExactQuotation()
    {
        var source = new ChatEvidenceNode("source", "PASSAGE", Guid.NewGuid(), "{\"Text\":\"Insurance limit: $100,000.\"}");
        var review = new ChatEvidenceNode("review", "PASSAGE_REVIEW", Guid.NewGuid(), "{\"ReviewCode\":\"REJECTED\"}");
        var graph = new ChatEvidenceGraph(Guid.NewGuid(), Guid.NewGuid(), [source, review], [new("review", "source", "REVIEWS_EXCERPT")]);
        var grounding = graph.Grounding("insurance limit", 3000);
        Assert.Contains("Insurance limit: $100,000.", grounding);
        Assert.Contains("REJECTED", grounding);
        Assert.Contains("REVIEWS_EXCERPT", grounding);
        using var payload = System.Text.Json.JsonDocument.Parse(grounding[(grounding.IndexOf('\n') + 1)..]);
        Assert.Equal(0, payload.RootElement.GetProperty("OmittedNodes").GetInt32());
    }

    [Fact]
    public void OversizedSourceIsNeverSilentlyClipped()
    {
        var source = new ChatEvidenceNode("source", "PASSAGE", Guid.NewGuid(), System.Text.Json.JsonSerializer.Serialize(new { Text = new string('x', 10000) }));
        var graph = new ChatEvidenceGraph(Guid.NewGuid(), Guid.NewGuid(), [source], []);
        Assert.Throws<InvalidOperationException>(() => graph.Grounding("source", 2000));
    }

    [Fact]
    public void WorkspaceReviewsEventsPacketsAndTasksRemainLinkedWithoutAdmission()
    {
        var matter = Guid.NewGuid(); var doc = Guid.NewGuid(); var version = Guid.NewGuid(); var passage = Guid.NewGuid(); var review = Guid.NewGuid(); var packet = Guid.NewGuid(); var task = Guid.NewGuid(); var ev = Guid.NewGuid();
        var workspace = new EvidenceWorkspaceDto(matter, [], [],
            [new(doc, matter, "record.txt", "text/plain", "PROCESSED", null, null, DateTime.UtcNow, [new(version, 1, new string('a', 64), "private", 20, "CLEAN", "PROCESSED", null, null, null, DateTime.UtcNow)])], [], new(matter, 1, [], [], []),
            [new() { LegalDocumentId = doc, Review = new() { IsPotentialPrivilege = true } }],
            [new() { PassageReviewId = review, LegalDocumentId = doc, Review = new() { LegalDocumentVersionId = version, LegalDocumentPassageId = passage, ReviewCode = "REJECTED", QuotedText = "Original quote", Assessment = "Attorney assessment", ProofGap = "Missing record" } }],
            [new(ev, review, "Actual event", DateTime.UtcNow, null, true, "Disputed date")],
            [new(task, review, null, "Follow up", null, null, null, null, "OPEN", "HIGH")],
            [new(Guid.NewGuid(), "Private view", "REVIEW", "record", null, doc)],
            [new(packet, "Packet", "DEPOSITION", null, [new(Guid.NewGuid(), review, "Exhibit A", 1, "Examination note")])],
            [new(Guid.NewGuid(), review, "PASSAGE_REVIEW", "{}", Guid.NewGuid(), DateTime.UtcNow)]);
        var source = new LegalDocumentPassageDto(passage, version, 2, null, 1, "Original quote", "NATIVE_TEXT", 1, null, "{}", "INVALIDATED");
        var graph = ChatEvidenceGraphProjection.Build(workspace, [source], [], [], [], []);
        graph.Validate();
        Assert.Contains(graph.Nodes, n => n.Kind == "PASSAGE" && n.PayloadJson.Contains("INVALIDATED"));
        Assert.Contains(graph.Nodes, n => n.Kind == "PASSAGE_REVIEW" && n.PayloadJson.Contains("REJECTED") && n.PayloadJson.Contains("Attorney assessment"));
        Assert.Contains(graph.Nodes, n => n.Kind == "SAVED_VIEW");
        Assert.Contains(graph.Nodes, n => n.Kind == "AUDIT");
        Assert.Contains(graph.Edges, e => e.Relationship == "FOLLOW_UP");
        Assert.Contains(graph.Edges, e => e.Relationship == "USES_REVIEWED_EXCERPT");
        Assert.Contains(graph.Edges, e => e.Relationship == "SOURCE_EVENT");
        Assert.DoesNotContain(graph.Edges, e => e.Relationship == "ADMITTED");
    }

    [Fact]
    public void UnavailablePassagesCannotLeakIntoAuthorizedGraph()
    {
        var matter = Guid.NewGuid();
        var workspace = new EvidenceWorkspaceDto(matter, [], [], [], [], new(matter, 0, [], [], []), [], [], [], [], [], [], []);
        var hidden = new LegalDocumentPassageDto(Guid.NewGuid(), Guid.NewGuid(), 1, null, 1, "Hidden source text", "NATIVE_TEXT", 1, null, null, "PROPOSED");
        var graph = ChatEvidenceGraphProjection.Build(workspace, [hidden], [], [], [], []);
        Assert.DoesNotContain("Hidden source text", graph.Grounding());
        Assert.DoesNotContain(graph.Nodes, n => n.Kind == "PASSAGE");
    }

    [Fact]
    public void MissingEndpointsRejectPersistedGraph()
    {
        var graph = new ChatEvidenceGraph(Guid.NewGuid(), Guid.NewGuid(), [], [new("missing", "missing", "SUPPORTS")]);
        Assert.Throws<InvalidOperationException>(graph.Validate);
    }
}
