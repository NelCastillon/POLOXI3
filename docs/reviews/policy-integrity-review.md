# Policy Detail integrity review

## Status

This review is not a claim that all twenty tabs and workflows are complete. The record-loading and mutation safety improvements below are implemented and regression-tested. Missing storage, workflow completion, and browser checks remain explicit follow-up work.

## Validation

- Subsequent capability work: aggregate coverage saves and policy-owned location/reinsurance APIs and editors are implemented. Schedule integration tests cover stale edits, tenant rejection, provenance checks, confirmed deletion, and rollback.
- `0191_PolicyScheduleReferenceConstraints.sql` applied successfully; all six schedule foreign keys report `is_not_trusted = 0`. Master country/currency keys are `CHAR(2)` / `CHAR(3)`, and new schedule columns match them.
- Certificate generation renders configured published inline or stored HTML as PDF with Microsoft.Playwright 1.66.0. Chromium was installed locally. External resources/scripts are blocked. PDF artwork overlay is explicitly deferred by the user; the unlicensed PDFsharp dependency and overlay implementation were removed.
- Latest targeted run: **28 passed, 0 failed**, including CSV/JSON parsing, a later-row import failure rolling back every row and audit, policy schedules, PDF renderer, PolicyDetail integrity, and renewal placement. Renew now reuses the existing placement chain without creating a policy; an existing `CRM.OpportunitySubmission` insert was corrected to match the live table.
- Certificate email delivery worker is registered and uses the existing notification platform, provider retries, exact generated-version ownership, and send/failure audits. SMTP acceptance is not recorded as recipient delivery. Live email/provider integration has not been exercised.
- Authenticated browser/theme checks were explicitly deferred by the user because Web/API hosts were not running. No hosts were started or user processes terminated.
- Deployment prerequisite: install Chromium for the API service identity using the published `playwright.ps1 install chromium` script (Linux: `install --with-deps chromium`). Browser installation is not performed on application requests. Browser-based UI interaction verification remains outstanding.

- Full `Ams.sln` build: successful.
- Targeted policy, accounting, endorsement, premium-finance, authenticated policy lookup, and submission/proposal tests: **128 passed, 0 failed**.
- New tests: `PolicyDetailIntegrityTests`, `PolicyIntegritySqlIntegrationTests`, and `PolicyLookupBoundaryTests`.
- Live read-only SQL test: servicing workspace schedules and term-history IDs compared against authoritative records for all 9 nondeleted deployed policies. Policy lookup and servicing workspace reject foreign tenants.
- `tests/sql/EndorsementFinanceRelationships.sql`: execution cancelled by the user; **not validated** in the final run. Valid SQLCMD `:ON ERROR EXIT` and `:r` directives were preserved. No automatic retry was made.
- No browser interaction verification was performed. No user processes were terminated. Unrelated working-tree changes were preserved.

## Table/API/UI inventory

| Tab | Authoritative read/source | Action/link status and remaining limits |
| --- | --- | --- |
| 0 Summary | Tenant-scoped bound policy register; linked account 360; policy accounting dashboard | Accounting fees, taxes, balance, and billing type come from the accounting response instead of zero/default placeholders. Service assignments use persisted account assignments. Counts are based on loaded linked records. |
| 1 Coverages | Aggregate policy coverage detail/field API | Coverage delete and stored-field removal require confirmation. Both editors use atomic detail/field saves with concurrency, parent checks, audit and rollback. |
| 2 Risk Items | `Policy.PolicyVehicle` through servicing workspace | Stable vehicle-ID detail navigation. Unknown values stay unknown. Add/change navigates to endorsement workflow rather than pretending to persist a local row. |
| 3 Drivers / Locations | `Policy.PolicyDriver` and `Policy.PolicyLocation` | Stable record-ID details; manual location entry and verified CSV/JSON import with explicit approval. No account-address substitution. |
| 4 Documents | DMS documents linked to the exact policy through the document API | Upload reload uses serialized policy loading. Download/preview use the tenant/policy/document-scoped document endpoint. Removed policy-number text searches of compliance documents from this tab; real compliance records remain on Compliance. |
| 5 Activities | `OPS.OperationalActivityLog` through servicing workspace | Stable activity-ID detail navigation; create action guarded. Activity type/outcome/channel options are backend-loaded. No invented workflow activity rows. |
| 6 Communications | Policy-linked `Comms.MessageThread` workspace records | Thread detail navigation and queued communication actions. Sending is not proof of delivery. Some specialized email/default semantics still need configuration review. |
| 7 Billing | Policy accounting dashboard, invoices/installments/splits | Invoice links use supported invoice-ID query format. View Invoice opens the persisted invoice, not whole-page browser printing. Email action uses existing tenant-scoped backend. Dedicated invoice printing was not implemented. |
| 8 Claims | Paginated claim search, then exact `PolicyId` filter | Claim creation guarded; configured loss types, initial status and priority used. Counts use records without a closed date, not a complete independent status-derived claims exposure metric. Handler/default assignment semantics need further review. |
| 9 Endorsements | Tenant/policy-scoped endorsement workspace | Existing endorsement workbench navigation retained; exact policy filter applied. Rewrite navigation goes to endorsement workbench and is not proof of a completed rewrite workflow. |
| 10 Renewals | Exact policy retention case plus persisted policy term history | Placement submission links use persisted IDs. Removed fabricated follow-up dates, carrier quote counts and submission-derived history. Review Renewal creates a review transaction; it does not confirm binding. |
| 11 Commissions | Persisted commission ledger, exact policy-number filter | Existing ledger records open by ID. Removed coverage-rate-derived ledger creation and creation triggered by navigation. Refresh guarded; Commission Management linked. No authoritative policy-ledger sync endpoint was found. Policy-number linkage needs normalization if duplicate numbers are allowed. |
| 12 Audit | `Policy.PolicyAuditEvent` workspace timeline | Actual persisted audit records retained, not activity-derived pseudo-audit. UI remains a timeline presentation, not a full field-difference/audit-detail viewer. |
| 13 Certificates | Paginated certificate search, then exact `PolicyId` filter | Existing certificate detail navigation retained. Configured certificate type required. Creation still uses existing certificate-status/default semantics; issuer/delivery/status configuration requires further review. Creating a record is not generating a certificate PDF. |
| 14 Compliance | Policy-scoped `Compliance.PolicyDocument` workspace read | Real compliance data and compliance-ID detail routes preserved; no DMS IDs substituted for compliance document IDs. |
| 15 Tasks | Exact policy-linked `OPS.TaskItem` workspace read with tenant-scoped IAM assignee join | Task links use `/workbench/tasks/{guid}` instead of an unsupported list query. No cancellation-derived fabricated tasks. |
| 16 Submissions | Paginated submission search, then exact persisted submission reference | Existing submission detail links retained. No submission search runs when the policy has no source submission reference. Target premium must not be interpreted as an actual returned quote. |
| 17 Carrier / UW | Carrier/underwriter metadata available on the policy register | Removed invented carrier Active status. Existing directory navigation retained. No full carrier appointment/appetite/underwriter relationship inventory is loaded here. Name-based directory query needs destination support or ID normalization. |
| 18 Relationships | Persisted policy account/carrier metadata | Account detail navigation retained; no invented relationship Active status. This is not a full normalized relationship graph or account-contact inventory. |
| 19 Reinsurance | No authoritative policy-linked storage/API found | Explicit unavailable state. No inferred treaties, ceded premium, attachments, or exposure values. Analytics navigation is not a reinsurance record workflow. |

## Cross-cutting fixes

- Authenticated policy lookup derives tenant scope from claims and propagates it to the service/repository SQL without changing the existing client URL.
- Serialized route reloads capture the policy ID and reject stale responses; pending forms and confirmations reset on policy changes.
- Shared policy action guard suppresses duplicate clicks and reports exception messages. Failed coverage deletion and failed field-removal saves retain confirmation state.
- Certificate, claim and submission search paging does not silently truncate at the first page; missing, premature-empty and unexpected-page responses raise load errors. Assignment user and endorsement type option lists still have existing caps and need completeness review.
- Policy schedules use stable GUID selection while retaining legacy description/license/subject query links. An unmatched explicit GUID produces no row rather than falling back to another display-value match.
- Document upload reload cannot bypass the serialized load path. DMS file records and compliance records remain separate objects with different IDs.
- No fabricated operational seeds, new unsupported workflow tables, or SQLCMD syntax removal was used to make validation pass.

## Outstanding work before claiming full all-tab completion

1. Policy-owned location/reinsurance persistence, manual entry, verified CSV/JSON imports, API contracts, and exact-ID details are implemented. Browser/theme verification is deferred. No account addresses or operational records were fabricated.
2. Coverage detail/field saves are atomic through the aggregate endpoint in both editors, with concurrency, parent/field checks, audit, and rollback tests. Additional mid-field-failure regression coverage remains outstanding.
3. Finish and verify actual certificate document generation/delivery, provider-backed e-signature, rewrite, and confirmed renewal binding semantics where requested. Current actions honestly describe draft/review/email-only behavior.
4. Normalize carrier/underwriter, policy-commission and relationship links where current display-name or policy-number linkage is insufficient.
5. Review all remaining operational defaults/configuration (certificate status/delivery, claim handler, communication channel behavior), lookup-list caps, and available source fields. Keep the DB authoritative.
6. Perform browser verification across all twenty tabs, all dialogs, navigation, route changes, repeat clicks, error states and light/dark themes. User-controlled app restart may be required for interface/record changes that hot reload cannot apply.
7. Complete the SQLCMD rollback test only when the user chooses to resume it; editor SQL80001 diagnostics do not invalidate valid SQLCMD syntax.
