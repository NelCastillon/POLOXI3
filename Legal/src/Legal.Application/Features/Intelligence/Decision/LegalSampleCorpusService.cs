using System.Text.Json;
using Legal.Application.Abstractions.Persistence;

namespace Legal.Application.Features.Intelligence.Decision;

public sealed record SampleCorpusReport(string State, int DocumentsCreated, IReadOnlyList<Guid> DocumentIds, IReadOnlyList<LegacySampleDocumentIssue> LegacyIssues);
public sealed record LegacySampleDocumentIssue(Guid DocumentId, Guid VersionId, string FileName, string StorageReference, int VerifiedPassages, int EvidenceItems, int SupportedPropositions, int MatterSessions);
public interface ILegalSampleCorpusRepository
{
    Task<SampleCorpusReport> InsertFixturesAsync(Guid tenantId, Guid actorId, Guid matterId, string packCode, IReadOnlyList<LegalSampleDocument> documents, CancellationToken cancellationToken = default);
    Task<bool> IsDocumentTypeConfiguredAsync(Guid tenantId, string packCode, string documentTypeCode, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LegacySampleDocumentIssue>> InspectLegacyAsync(Guid tenantId, Guid matterId, CancellationToken cancellationToken = default);
}
public interface ILegalSampleCorpusService
{
    Task<SampleCorpusReport> GenerateAsync(Guid tenantId, Guid actorId, Guid matterId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LegacySampleDocumentIssue>> InspectLegacyAsync(Guid tenantId, Guid matterId, CancellationToken cancellationToken = default);
}

public sealed record LegalSampleDocument(string Key, string Text);

public static class LegalSampleDocumentBuilder
{
    private static string Header(DecisionMatterDto matter) => $"SYNTHETIC TEST DOCUMENT — NOT AUTHENTICATED EVIDENCE OR LEGAL AUTHORITY.\n\nMatter: {matter.Title}\nJurisdiction: {matter.Jurisdiction ?? "Unknown"}\nSubtype: {matter.Subtype ?? "Unknown"}\n\nThis account reproduces supplied case data for testing only. Missing facts remain unknown. Statements, contradictions, causation, coverage and legal sufficiency require independent verification.\n\n";

    public static IReadOnlyList<LegalSampleDocument> BuildPersonalInjury(DecisionMatterDto matter, PersonalInjuryProfileDto profile)
    {
        if (profile.DecisionMatterId != matter.DecisionMatterId) throw new InvalidOperationException("Profile does not belong to the selected matter.");
        var header = Header(matter);
        return
        [
            new("incident", header + "SUPPLIED INCIDENT ACCOUNT\n\n" + JsonSerializer.Serialize(new { profile.IncidentTypeCode, profile.IncidentDate, profile.IncidentTime, profile.IncidentLocation, profile.IncidentCity, profile.IncidentCounty, profile.IncidentState, profile.IncidentSummary, profile.LiabilitySummary, profile.IncidentVehicles, profile.Witnesses })),
            new("medical", header + "SUPPLIED INJURY AND TREATMENT ACCOUNT — NOT A MEDICAL RECORD\n\n" + JsonSerializer.Serialize(new { profile.InjurySummary, profile.TreatmentSummary, profile.Injuries, profile.Treatments, profile.MedicalBills })),
            new("coverage-damages", header + "SUPPLIED COVERAGE AND DAMAGES ACCOUNT — NOT AN INSURANCE CONTRACT\n\n" + JsonSerializer.Serialize(new { profile.DamagesSummary, profile.InsurancePolicies, profile.Damages, profile.Liens, profile.Demands, profile.Negotiations, profile.Settlements }) + "\n\nSUPPLEMENTAL SUPPLIED ACCOUNTS (NOT VERIFIED)\n\n" + JsonSerializer.Serialize(profile.SupplementalFacts))
        ];
    }

    public static IReadOnlyList<LegalSampleDocument> BuildRealProperty(DecisionMatterDto matter, RealPropertyProfileDto profile)
    {
        if (profile.MatterId != matter.DecisionMatterId) throw new InvalidOperationException("Profile does not belong to the selected matter.");
        var header = Header(matter);
        return profile.Records.Where(r => !r.IsDeleted).OrderBy(r => r.RecordId).Select(r => new LegalSampleDocument($"record-{r.RecordId:N}",
            header + $"SUPPLIED PROPERTY DOSSIER ACCOUNT: {r.Title}\nSection: {r.SectionCode}\nSelected question: {profile.DecisionContractCode ?? "Unknown"}\nSummary: {profile.Summary ?? "Unknown"}\n\n" +
            string.Join("\n\n", r.Values.Where(v => !v.IsDeleted).OrderBy(v => v.FieldCode).Select(v => $"{v.FieldCode}: {v.DisplayValue ?? "Unknown"}")))).ToArray();
    }
}

public sealed class LegalSampleCorpusService(
    ILegalDecisionRepository decisions,
    IRealPropertyRepository realProperty,
    ILegalDocumentCorpusRepository corpus,
    ILegalSampleCorpusRepository samples) : ILegalSampleCorpusService
{
    public Task<IReadOnlyList<LegacySampleDocumentIssue>> InspectLegacyAsync(Guid tenantId, Guid matterId, CancellationToken cancellationToken = default)
        => samples.InspectLegacyAsync(tenantId, matterId, cancellationToken);

    public async Task<SampleCorpusReport> GenerateAsync(Guid tenantId, Guid actorId, Guid matterId, CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty || actorId == Guid.Empty) throw new ArgumentException("Authenticated tenant and actor are required.");
        var matter = await decisions.GetMatterAsync(tenantId, matterId, cancellationToken) ?? throw new KeyNotFoundException("Matter not found in the authenticated tenant.");
        var legacy = await InspectLegacyAsync(tenantId, matterId, cancellationToken);
        if (legacy.Count != 0) return new("ATTENTION", 0, [], legacy);
        var existing = await corpus.GetMatterDocumentsAsync(tenantId, matterId, cancellationToken);
        // Preserve all existing documents, including user edits and earlier fixtures.
        if (existing.Count != 0) return new("UNCHANGED", 0, existing.Select(d => d.LegalDocumentId).ToArray(), []);
        var pack = matter.MatterTypeCode;
        IReadOnlyList<LegalSampleDocument> documents = pack switch
        {
            "PERSONAL_INJURY" => LegalSampleDocumentBuilder.BuildPersonalInjury(matter, await decisions.GetPersonalInjuryProfileAsync(tenantId, matterId, cancellationToken) ?? throw new InvalidOperationException("Save the Personal Injury profile before generating samples.")),
            "REAL_PROPERTY" => LegalSampleDocumentBuilder.BuildRealProperty(matter, await realProperty.GetProfileAsync(tenantId, matterId, cancellationToken) ?? throw new InvalidOperationException("Save the Real Property profile before generating samples.")),
            _ => throw new InvalidOperationException("Sample documents are supported for Personal Injury and Real Property only.")
        };
        if (documents.Count == 0) throw new InvalidOperationException("Save structured profile records before generating samples.");
        if (!await samples.IsDocumentTypeConfiguredAsync(tenantId, pack!, "SYNTHETIC_CASE_ACCOUNT", cancellationToken))
            throw new InvalidOperationException("Synthetic document configuration is missing; apply migration 0506 first.");
        return await samples.InsertFixturesAsync(tenantId, actorId, matterId, pack!, documents, cancellationToken);
    }
}
