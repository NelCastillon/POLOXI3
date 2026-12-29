# Enterprise date/time rollout

## Policy

- Calendar dates: SQL DATE, C# DateOnly, JSON yyyy-MM-dd. Never convert policy effective/expiration dates or DOB to UTC.
- Instants: existing UTC DATETIME2 storage contracts, explicit Z/offset JSON, user preference then tenant timezone then UTC for display.
- User display timezone is IAM.User.TimeZoneCode; business timezone is Core.Tenant.TimeZoneId (or an explicitly configured workflow/branch timezone).
- Server-local time and browser timezone are not business timezone defaults.
- Invalid configured zones must be reported. A labeled UTC display fallback is acceptable during settings-load failure, not silent server-local conversion.
- Local timestamp entry rejects DST gaps/ambiguity unless an explicit offset is selected. Date filters use half-open UTC bounds calculated from the selected local calendar day.

## Implemented initial phase

- EnterpriseTime utilities for known-UTC storage normalization, explicit-zone display, local-to-UTC validation, and DST-aware day boundaries.
- StoredUtcJsonConverter is opt-in per known UTC field; no global DateTime converter was installed because legacy fields mix dates and instants.
- Authenticated GET api/time-context reads only the authenticated user's tenant/user timezone settings.
- Scoped EnterpriseTimeDisplay uses an identity-aware cache and explicitly labeled fallback; shared AppTimelinePanel no longer calls server ToLocalTime().
- PolicyReinsuranceRecord effective/expiration fields use DateOnly. Existing Dapper DateOnly handler now sends DbType.Date. Schedule CreatedDateUtc has opt-in UTC serialization.
- Solution build passed. Twelve temporal, schedule, and CSV/JSON parser tests passed, including 23/25-hour DST days, ambiguous/nonexistent local times, offset JSON, and database rollback.

## Pending rollout

### Latest migrated slice

- PolicyDetail activity, communication and audit rows retain UTC values and format only at rendering; PolicyScheduleDetail activity timestamps use the same explicit display zone.
- Shared audit panel, bind authorization timestamps and header notification timestamps no longer use server-local conversion.
- Nullable schedule verification/modification and policy transaction lifecycle timestamps use an opt-in nullable UTC converter. Null remains null; offset-free timestamp input is rejected.
- Renewal initiation loads configured tenant timezones, calculates each tenant's calendar date in .NET, and passes typed dates to SQL via OPENJSON. Eligibility and next-action dates use those tenant dates; audit timestamps remain UTC. Lead days retain existing calendar-day semantics; no weekend/holiday exclusion was introduced.
- Preference saves through shared user, tenant and agency API clients now refresh settings immediately; the shell rerenders on refresh. Failed saves do not invalidate settings, and identity changes during in-flight loads cannot publish stale zones.
- Dedicated renewal-initiation SQL regression passed for tenant midnight, calendar-day cutoffs, next-action dates and idempotency. Its tenant-wide rollback fixture is isolated from parallel SQL tests to prevent fixture-induced deadlocks.
- Expanded migrations include renewal pages, e-sign queue, document hub, claims activities, audit date filters, scheduled reports, certificate audits, portal pages, account/policy/carrier/document configuration formatters, policy document sharing, workbench calendar/activity displays, submission transmissions and lead phone-compliance input.
- Calendar ranges and local timestamp input use explicit zones with DST validation. Quote effective dates and carrier appointment dates remain calendar dates. Audit filters retain the existing inclusive API end-bound contract, derived from the next local midnight.
- Solution build passed. The latest combined regression run passed all 33 temporal, endpoint-boundary, policy-integrity, schedule and renewal tests. Subsequent submission/lead migrations compile successfully.
- Latest inventory: zero remaining ToLocalTime/ToUniversalTime calls in Web C#/Razor sources (excluding generated bin/obj). A source regression guard enforces this boundary. This does not establish that every legacy timestamp/date contract has been migrated.
- Timezone options use the existing active Master.TimeZone catalog through authenticated api/time-context/options. Profile, User Preferences, User Detail, Agency Business Hours and platform Tenant Provisioning load this catalog. Existing settings absent from the active catalog remain visible in native preference editors rather than being silently replaced.
- Tenant Preferences, Support and Notification Settings workflow deadlines and Commission Exceptions use explicit-zone local entry/UTC persistence. Their verified deadline/audit DTO fields and requests have opt-in UTC serialization; offset-free deadline input is rejected.
- Account event timeline grouping now uses the displayed calendar day. Agreement audit, finance generation, compliance acknowledgement/version, and selected binding/platform timestamps use explicit-zone formatting.
- Latest focused validation: 8 timezone endpoint tests and 12 temporal/contract/renewal tests passed. One null-tenant multi-zone SQL test is explicitly skipped because the integration database has only one tenant with authoritative bound policy and renewal settings; no second-tenant operational policy was fabricated. Single-tenant renewal tests passed at winter midnight and both DST transition dates.
- Latest continuation: Web project build passed; 27 temporal, commission-contract, renewal and onboarding-safety tests passed, with the same one missing-fixture skip. API test rebuild was blocked by running Ams.Api PID 11436 locking Application/Infrastructure DLLs (MSB3027/MSB3021); the host was not terminated.
- Agency Profile, campaign list/builder, user administration and Automation Job Scheduler now load active timezone options through the API. System Settings loads its timezone catalog and current tenant setting; its pre-existing placeholder save/reset behavior was not replaced by this temporal slice.
- Compliance effective dates remain unshifted legacy DATETIME2 date-picker values. Publication, retirement, creation and acknowledgement timestamps use explicit display zones, including search/export and lifecycle labels. Catastrophe scheduling uses explicit-zone local input conversion.
- Commission approval, processing, resolution and issuance request/response fields now use opt-in UTC serialization verified against live Commission schema metadata. DateOnly commission dates remain unchanged. Regression tests cover missing-offset rejection, offset normalization, null preservation and calendar-date JSON.

### Broader legacy contract/editor review

- User Edit Drawer, Tenant Edit Drawer and Portal My Account now use API-loaded active timezone names instead of free-text timezone inputs. Persisted values outside the active catalog remain visible; lookup errors are surfaced rather than replaced with fabricated options.
- Remaining commission audit/accounting DTO timestamps use opt-in UTC converters, including positional-record imported, matched, approved, resolved, paid, created and modified fields. A reflection regression guard checks every commission DTO UTC DateTime property for an explicit converter. Business DateOnly fields remain unchanged.
- User login, password-change, lockout and audit timestamps and tenant creation time now have explicit UTC serialization. Tenant GoLiveDateUtc retains its legacy calendar-date contract.
- Validation for this continuation: Web build successful; 25 focused temporal/renewal/onboarding cases passed before the identity extension, followed by all 14 expanded temporal migration guard cases passing. No fresh API or browser validation is claimed.
- Review identified a separate portal preference: Portal.MyAccountProfile.TimeZone is not the IAM user/Core tenant display preference. No silent synchronization was added. Its intended ownership, backend catalog validation and successful platform/portal lookup coverage need explicit follow-up.
- Access-review StartDateUtc/EndDateUtc require confirmed storage/input semantics before conversion. Other noncommission legacy contracts still require individual storage verification; zero server-local calls is not evidence of a completed application-wide contract migration.

The pending items below apply to the remaining, not-yet-migrated contracts/components and modules.

1. Apply opt-in timestamp serialization to all verified UTC nullable/nonnullable DTO/request properties. Preserve date-only compatibility explicitly; do not relabel unknown historical data.
2. Maintain the zero-server-local-call guard. Continue semantic review of calendar grouping/defaults and AppTimelinePanel callers to ensure they provide UTC instants, not already-converted local values.
3. Enable the null-tenant multi-zone worker regression when an authoritative second-tenant policy fixture is available. Single-tenant DST fixtures are implemented. Audit other calendar/automation scheduling timezone rules and persisted UTC deadline calculations.
4. Migrate remaining modules in Table/API/UI order: CRM/accounts, documents/e-sign/certificates, claims, billing/commissions, operations/calendar, automation, administration and portals.
5. Extend endpoint tests to successful database-backed and cross-tenant reads; add browser checks with different server/user zones. Identity-change, failed-save, nullable UTC and missing/invalid endpoint identity regressions are implemented.
6. Continue review of legacy free-text timezone editors and backend timezone validation. Active catalogs and shared preference-save refresh are implemented for the migrated editors; do not replace missing operational settings with fabricated defaults.

## Compatibility and safety

No blanket SQL timezone conversion or DateTime Dapper handler was added. FromStoredUtc must only be used for fields whose UTC storage contract is proven. DateTimeKind.Unspecified is relabeled UTC only at that explicit boundary; Local is rejected. Full application migration is not complete.
