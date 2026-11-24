using System.Reflection;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class LegalSampleCorpusTests
{
    private static DecisionMatterDto Matter(string type) => new(Guid.NewGuid(), "Test parties", type, "California", null, null, "DRAFT", DateTime.UtcNow, null);

    [Fact]
    public void PersonalInjuryUsesPersistedFactsWithoutInventedFractureOrCgl()
    {
        var matter = Matter("PERSONAL_INJURY");
        var documents = LegalSampleDocumentBuilder.BuildPersonalInjury(matter, new(matter.DecisionMatterId) { IncidentSummary = "Rear impact disputed", InjurySummary = "Neck strain", TreatmentSummary = "No surgery" });
        var text = string.Join("\n", documents.Select(d => d.Text));
        Assert.Contains("Rear impact disputed", text);
        Assert.Contains("Neck strain", text);
        Assert.DoesNotContain("fracture", text);
        Assert.DoesNotContain("1,000,000", text);
        Assert.All(documents, d => Assert.StartsWith("SYNTHETIC TEST DOCUMENT", d.Text));
    }

    [Fact]
    public void RealPropertyPreservesDisputedAmountsAndUnknowns()
    {
        var matter = Matter("REAL_PROPERTY");
        var profile = new RealPropertyProfileDto { MatterId = matter.DecisionMatterId, Records = [new() { RecordId = Guid.NewGuid(), Title = "Disputed ledger", SectionCode = "FINANCIAL", Values = [new() { FieldCode = "BALANCE", NumberValue = 4800m }, new() { FieldCode = "CREDIT", TextValue = "Tenant alleges 1200; landlord disputes receipt" }, new() { FieldCode = "UNKNOWN" }] }] };
        var text = Assert.Single(LegalSampleDocumentBuilder.BuildRealProperty(matter, profile)).Text;
        Assert.Contains("BALANCE: 4800", text);
        Assert.Contains("Tenant alleges 1200", text);
        Assert.Contains("UNKNOWN: Unknown", text);
        Assert.DoesNotContain("legally sufficient service finding", text);
    }

    [Fact]
    public void BuildersRejectCrossMatterProfiles()
    {
        var matter = Matter("PERSONAL_INJURY");
        Assert.Throws<InvalidOperationException>(() => LegalSampleDocumentBuilder.BuildPersonalInjury(matter, new(Guid.NewGuid())));
        Assert.Throws<InvalidOperationException>(() => LegalSampleDocumentBuilder.BuildRealProperty(matter, new() { MatterId = Guid.NewGuid() }));
    }

    [Fact]
    public async Task LegacyBlocksGenerationWithoutRewrites()
    {
        var fixture = new Fixture("PERSONAL_INJURY");
        fixture.Legacy = [new(Guid.NewGuid(), Guid.NewGuid(), "fake.pdf", "seed://placeholder", 5, 5, 3, 2)];
        var report = await fixture.Service.GenerateAsync(fixture.Tenant, fixture.Actor, fixture.Matter.DecisionMatterId);
        Assert.Equal("ATTENTION", report.State);
        Assert.Equal(0, fixture.InsertCalls);
    }

    [Theory]
    [InlineData("PERSONAL_INJURY", 3)]
    [InlineData("REAL_PROPERTY", 1)]
    public async Task SharedDirectInsertionUsesProfileFactsAndPreservesExistingDocuments(string pack, int count)
    {
        var fixture = new Fixture(pack);
        var first = await fixture.Service.GenerateAsync(fixture.Tenant, fixture.Actor, fixture.Matter.DecisionMatterId);
        Assert.Equal("SYNTHETIC_FIXTURE", first.State);
        Assert.Equal(count, first.DocumentsCreated);
        Assert.Equal(pack, fixture.InsertedPack);
        Assert.All(fixture.Inserted, d => Assert.StartsWith("SYNTHETIC TEST DOCUMENT", d.Text));
        var second = await fixture.Service.GenerateAsync(fixture.Tenant, fixture.Actor, fixture.Matter.DecisionMatterId);
        Assert.Equal("UNCHANGED", second.State);
        Assert.Equal(0, second.DocumentsCreated);
        Assert.Equal(1, fixture.InsertCalls);
    }

    [Fact]
    public async Task MissingDatabaseConfigurationRejectsInsertion()
    {
        var fixture = new Fixture("PERSONAL_INJURY") { Configured = false };
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.GenerateAsync(fixture.Tenant, fixture.Actor, fixture.Matter.DecisionMatterId));
        Assert.Equal(0, fixture.InsertCalls);
    }

    private sealed class Fixture
    {
        public Guid Tenant = Guid.NewGuid(), Actor = Guid.NewGuid();
        public DecisionMatterDto Matter;
        public List<LegalDocumentDto> Documents = [];
        public IReadOnlyList<LegacySampleDocumentIssue> Legacy = [];
        public IReadOnlyList<LegalSampleDocument> Inserted = [];
        public string? InsertedPack;
        public int InsertCalls;
        public bool Configured = true;
        public ILegalSampleCorpusService Service { get; }
        public Fixture(string pack)
        {
            Matter = LegalSampleCorpusTests.Matter(pack);
            Service = new LegalSampleCorpusService(
                Proxy<ILegalDecisionRepository>((m, a) => m.Name switch {
                    "GetMatterAsync" => Task.FromResult<DecisionMatterDto?>(Matter),
                    "GetPersonalInjuryProfileAsync" => Task.FromResult<PersonalInjuryProfileDto?>(new(Matter.DecisionMatterId) { IncidentSummary = "Persisted incident" }),
                    _ => throw new NotSupportedException(m.Name) }),
                Proxy<IRealPropertyRepository>((m, a) => m.Name == "GetProfileAsync" ? Task.FromResult<RealPropertyProfileDto?>(new() { MatterId = Matter.DecisionMatterId, Records = [new() { RecordId = Guid.NewGuid(), SectionCode = "PROPERTY", Title = "Saved property" }] }) : throw new NotSupportedException(m.Name)),
                Proxy<ILegalDocumentCorpusRepository>((m, a) => m.Name == "GetMatterDocumentsAsync" ? Task.FromResult<IReadOnlyCollection<LegalDocumentDto>>(Documents.ToArray()) : throw new NotSupportedException(m.Name)),
                Proxy<ILegalSampleCorpusRepository>((m, a) => m.Name switch {
                    "InspectLegacyAsync" => Task.FromResult(Legacy),
                    "IsDocumentTypeConfiguredAsync" => Task.FromResult(Configured),
                    "InsertFixturesAsync" => Insert((string)a![3]!, (IReadOnlyList<LegalSampleDocument>)a[4]!),
                    _ => throw new NotSupportedException(m.Name) }));
        }
        private Task<SampleCorpusReport> Insert(string pack, IReadOnlyList<LegalSampleDocument> samples)
        {
            InsertCalls++;
            InsertedPack = pack;
            Inserted = samples;
            foreach (var sample in samples)
                Documents.Add(new(Guid.NewGuid(), Matter.DecisionMatterId, sample.Key, "text/plain", "SYNTHETIC_FIXTURE", "SYNTHETIC_CASE_ACCOUNT", pack, DateTime.UtcNow, []));
            return Task.FromResult(new SampleCorpusReport("SYNTHETIC_FIXTURE", Documents.Count, Documents.Select(d => d.LegalDocumentId).ToArray(), []));
        }
    }
    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> invoke) where T : class
    {
        var proxy = DispatchProxy.Create<T, TestProxy>();
        ((TestProxy)(object)proxy).Handler = invoke;
        return proxy;
    }
    public class TestProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args);
    }
}
