# Shared synthetic document administration

This utility calls the same application service as the Personal Injury and Real Property sample API. It is an explicit administrative operation, not startup seed logic or a separate fixture generator.

1. Apply and track `0506_SyntheticCaseDocumentClassification.sql` on the chosen operational database using the normal migration procedure.
2. Run `dotnet run --project Legal/tools/RealPropertyDocumentSeed -- <API-directory> <tenant-guid> <matter-guid> <administrative-actor-guid> --apply` from the repository root.
3. Refresh the matter Documents workspace and Real Property Profile.

The utility reads API appsettings plus Development overrides and environment variables. It never embeds credentials, runs database migrations automatically or calls AI models. Confirm the resolved database and obtain authorization for the selected matter before running.

Directly inserted synthetic case records reproduce the persisted module profile: incident/medical/coverage accounts for PI and structured dossier records for RP. They are NOT executed legal instruments, genuine medical records, authenticated evidence, or service-ready forms. Passages and evidence remain PROPOSED; propositions remain ALLEGED and non-authoritative. The existing Arroyo Vista originals and source links are preserved without replacement.

These fixtures are for UI/repository tests only. No originals are stored, malware scan or extraction is performed, or model called. The fixture:// reference explicitly denotes absent file storage; the NOT_SCANNED status prevents preview through the normal download endpoint. Text hashes describe fixture text, not a stored original.

All document/version/passage/evidence/proposition/association records are inserted in one tenant-scoped transaction. Existing documents cause a no-op, including on retries; no profile edits, automatic source links or decisions are created. For upload, extraction, download or evidence-verification tests, upload real stored files through the normal intake path instead.

Use `--report` instead of `--apply` for a read-only legacy placeholder report. It lists seed:// versions, VERIFIED passage counts, evidence/proposition dependencies and the matter's session count (not a claim that every session consumed the source). Generation returns ATTENTION when legacy placeholders exist. Repair requires a separate explicit, audited operation; this tool never downgrades historical evidence or rewrites decisions.

The request actor must be the real administrative user performing/authorizing this operation. It is not an API authentication bypass. Failures are surfaced and the entire fixture transaction rolls back.
