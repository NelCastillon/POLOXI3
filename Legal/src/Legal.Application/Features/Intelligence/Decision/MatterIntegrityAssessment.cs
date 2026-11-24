namespace Legal.Application.Features.Intelligence.Decision;

public sealed record MatterIntegrityFinding(string Code, string Severity, string Description, string Action, IReadOnlyList<string> SourceFields);

public sealed record MatterIntegrityAssessment(string Status, IReadOnlyList<MatterIntegrityFinding> Findings)
{
    public bool RequiresReview => !string.Equals(Status, "PARTIAL", StringComparison.OrdinalIgnoreCase) || Findings.Any(f => string.Equals(f.Severity, "CRITICAL", StringComparison.OrdinalIgnoreCase) || string.Equals(f.Severity, "HIGH", StringComparison.OrdinalIgnoreCase));
}

public static class MatterIntegrityEvaluator
{
    public static MatterIntegrityAssessment Evaluate(MatterContextSnapshot? snapshot, bool profileLoadFailed = false, PersonalInjuryProfileDto? profile = null)
    {
        if (snapshot is null || !snapshot.HasAnyContext)
            return new("UNAVAILABLE", []);

        var findings = new List<MatterIntegrityFinding>();
        string? Value(IEnumerable<MatterContextField> fields, string label) =>
            fields.FirstOrDefault(f => f.Label == label && f.HasValue)?.Value;
        static string Normalize(string? text) => string.Join(' ', (text ?? "").Trim().Replace('_', ' ').Replace('-', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));
        static bool Is(string? value, string expected) => string.Equals(Normalize(value), expected, StringComparison.OrdinalIgnoreCase);
        static bool Contains(string? value, string phrase) => Normalize(value).Contains(phrase, StringComparison.OrdinalIgnoreCase);

        var subtype = Value(snapshot.Decision, "Subtype");
        if (Is(subtype, "wrongful death"))
            findings.Add(new("CLAIM_FRAMEWORK_PREREQUISITES", "CRITICAL",
                "The supplied subtype is wrongful death. This snapshot cannot establish a death, decedent, eligible claimant, or the applicable claim framework.",
                "Review the claim classification, identities, underlying records, and governing law before a definitive assessment.", ["Subtype"]));

        var settlement = Value(snapshot.PersonalInjuryProfile, "Settlement Status");
        var stage = Value(snapshot.PersonalInjuryProfile, "Current Stage");
        var litigation = Value(snapshot.PersonalInjuryProfile, "Litigation Status");
        if (Is(settlement, "disbursed") && (Is(stage, "negotiation") || Is(stage, "negotiating") || Is(litigation, "discovery")))
        {
            var fields = new List<string> { "Settlement Status" };
            if (Is(stage, "negotiation") || Is(stage, "negotiating")) fields.Add("Current Stage");
            if (Is(litigation, "discovery")) fields.Add("Litigation Status");
            findings.Add(new("SETTLEMENT_STAGE_RECONCILIATION", "CRITICAL",
                $"The supplied settlement status is '{settlement}', current stage is '{stage ?? "not supplied"}', and litigation status is '{litigation ?? "not supplied"}'. They may refer to different events or dates.",
                "Reconcile the settlement, payment, litigation and negotiation records and dates before treating the matter as resolved.", fields));
        }

        var court = Value(snapshot.LegalScope, "Court Level (supplied, pending validation)");
        if ((Contains(court, "appeal") || Is(court, "appellate")) && (Is(stage, "policy limits demand") || Is(stage, "demand")))
            findings.Add(new("FORUM_POSTURE_RECONCILIATION", "HIGH",
                $"The supplied court level is '{court}' and the current stage is '{stage}'. Their procedural relationship is not established by these fields.",
                "Verify the forum, proceeding, dates and procedural posture.", ["Court Level (supplied, pending validation)", "Current Stage"]));

        var liability = Value(snapshot.Facts, "Liability Summary (alleged)");
        if (Contains(liability, "negligence per se"))
            findings.Add(new("STATUTORY_THEORY_REVIEW", "HIGH",
                "The supplied liability summary asserts a negligence-per-se theory. The snapshot alone does not establish a governing provision, violation, causation, or applicability.",
                "Identify and verify the cited provision, applicable jurisdiction, required elements, facts and any defenses against authoritative sources.", ["Liability Summary (alleged)"]));

        if (profile is not null)
        {
            var incident = Normalize(profile.IncidentTypeCode);
            var vehicleIncident = Contains(incident, "collision") || Is(incident, "rollover") || Is(incident, "pedestrian struck") || Is(incident, "bicycle struck") || profile.IncidentVehicles.Count > 0;
            foreach (var policy in profile.InsurancePolicies.Where(p => Is(p.CoverageTypeCode, "homeowners") && vehicleIncident))
                findings.Add(new("POLICY_EXPOSURE_REVIEW", "HIGH",
                    "A supplied homeowners policy appears alongside a vehicle incident; the record does not establish whether this policy covers the claimed exposure.",
                    "Review the insured, policy terms, exclusions, endorsements, accident facts and applicable coverage records.", [$"Insurance policy {policy.Id}: CoverageTypeCode", "Incident Type"]));
            foreach (var damage in profile.Damages.Where(d => Is(d.DamageTypeCode, "lost earning capacity") && !d.IsEconomic))
                findings.Add(new("DAMAGE_CLASSIFICATION_REVIEW", "HIGH",
                    "A supplied lost-earning-capacity record is marked non-economic; its category and the nature of the claimed loss require review.",
                    "Verify the loss description, classification and governing jurisdiction before relying on damage totals.", [$"Damage {damage.Id}: DamageTypeCode", $"Damage {damage.Id}: IsEconomic"]));
            foreach (var deadline in profile.Deadlines.Where(d => Is(d.RuleSourceCode, "discovery rule") && !Is(d.VerificationState, "verified") && !Is(d.VerificationState, "attorney confirmed")))
                findings.Add(new("LIMITATIONS_ACCRUAL_REVIEW", "HIGH",
                    "A supplied deadline references the discovery rule without a verified or attorney-confirmed status. The accrual date and any delayed-discovery basis are not established by this record.",
                    "Verify the governing rule, relevant dates, discovery facts, tolling, and calculation; do not rely on the candidate deadline alone.", [$"Deadline {deadline.Id}: RuleSourceCode", $"Deadline {deadline.Id}: VerificationState"]));
        }

        if (profileLoadFailed)
            findings.Add(new("PROFILE_UNAVAILABLE", "HIGH", "The personal-injury profile could not be loaded; its absence is not evidence that it is empty.",
                "Restore access to the profile and rerun the assessment.", []));

        return new("PARTIAL", findings);
    }
}
