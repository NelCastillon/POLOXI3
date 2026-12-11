# CRM lifecycle review and implemented corrections

## Scope and evidence

Scope: `/crm/*` and downstream Lead → Account → Opportunity → Submission → Market / QuoteRequest → Quote → CustomerAuthorization → BindRequest → Policy handoffs.

This review combines source inspection, read-only SQL Server catalog/data inspection, implementation, compilation, and focused regression tests. It is not a certification of every CRM route or a completed end-to-end placement test. The changes do not migrate schema or repair operational records.

## Critical database finding

The inspected database uses these Master LEAD status IDs: NEW=3, ASSIGNED=4, WORKING=5, QUALIFIED=6, CONVERTED=7, DISQUALIFIED=8. IDs 1 and 2 belong to Account statuses. Existing Lead creation, conversion, and UI code treated unrelated numeric ordinals as Lead statuses.

At inspection time, 42 of 47 Lead records referenced IDs 1/2. These counts describe that inspection, not an invariant. Historical rows were **not** modified. Repair requires record-level reconciliation against nurturing stages, conversion history, linked accounts/opportunities, and audit evidence; blindly replacing IDs would invent lifecycle state.

Live `CRM.Lead.InterestedService` is `nvarchar(200)`, whereas requests and several forms previously allowed 1,000 characters.

## Implemented corrections

### Table/schema alignment

- Resolve active Lead status IDs through `Master.StatusCode` and the LEAD category instead of assuming ordinals.
- Normalize existing workflow aliases to catalog codes; reject unconfigured statuses rather than writing another category's ID.
- Match InterestedService request/form limits to the actual 200-character column.
- Project status names only from the LEAD category and estimated premiums from active same-tenant interest lines.
- Keep annual revenue separate from estimated premium in conversion and affected CRM displays/forms.

### API and persistence

- Added a resource boundary filter for Leads and Opportunities controllers. Mapped root/child IDs must belong to the authenticated tenant; nested resources must belong to the requested parent. Body upsert resource IDs are checked too.
- Registered the resource filter before entity audit handling, after the existing authenticated tenant boundary filter.
- Stamp Lead create/update/conversion actors from authenticated identity rather than accepting forged actor values for those actions.
- Make Lead creation, primary-contact synchronization, and phone-compliance synchronization transactional.
- Reject direct Converted status without a conversion record, and reject first-time conversion of disqualified or inconsistently converted Leads.
- Scope conversion lookups and owner validation to the tenant. Preserve the existing conversion transaction and locking.
- Preserve Lead fields during workflow/assignment updates by fetching the authoritative Lead and building a complete request, without guessed status IDs.
- Verify quote ownership against the submission route before editing. Reject edits to selected/bound offers and requests to set Selected/Bound through generic quote editing; enforce guards at service and locked persistence boundaries.

### Blazor handoffs

- Bulk conversion now calls the existing transactional conversion endpoint rather than separately creating Account, Opportunity, and Lead updates.
- Conversion supplies the required opportunity title from the selected Lead/account name.
- Removed controls that implied an optional account/opportunity conversion or unrelated optional workflow side effects.
- Assignment no longer falsely advances a new Lead to Contacted or overwrites InterestedService with assignment notes.
- Editing uses raw Lead fields rather than display-derived priority/source/revenue values.
- Premium metrics use interest-line premium, not annual revenue; affected create/edit fields explicitly capture annual revenue.
- CSV import explicitly expects AnnualRevenue and rejects the ambiguous legacy Premium column instead of storing premium as revenue.
- Scoring and duplicate review navigate directly to the selected Lead ID.

## Remaining prioritized findings

| Priority | Finding | Required follow-up |
| --- | --- | --- |
| Critical | Historical Leads reference non-Lead status categories. | Approve a reconciled repair plan and test it against a backup; preserve evidence and audit changes. No automatic repair was performed. |
| High | New ownership filtering covers mapped Leads/Opportunities resources, not every CRM controller, compliance child ID, or ID-only Submission endpoint. | Extend an endpoint-by-endpoint ownership/permission review. Existing global tenant validation is not sufficient proof of record ownership. |
| High | Conversion can implicitly match an Account by name OR email OR phone; contact reuse can cross Account boundaries within the tenant. | Define explicit identity/linking policy and ambiguity handling before changing matching behavior. |
| High | First conversion and existing-conversion submission-draft retry use different owner resolution paths. | Align retry authorization/ownership validation and exercise concurrent retries. |
| High | The Leads action labeled Merge only disqualifies duplicates and records notes. | Implement an approved relationship-preserving merge or rename the action to describe its actual effect. It does not migrate relationships. |
| High | Separate Master Lead status, tenant CRM LeadStatus configuration, and static board-stage vocabulary can diverge. | Define one authoritative selectable vocabulary and synchronize configuration/board behavior. Current writes fail closed for unsupported catalog codes. |
| High | Legacy/direct bind and policy creation paths need deeper transition verification. | Verify carrier evidence, authorization, idempotency, and policy-service ownership across all entry points. Do not equate transport success with confirmed coverage. |
| Medium | Assignment/disqualification history writes remain separate calls; disqualification reason capture is incomplete. | Add an approved atomic backend action and database-backed reason configuration. |
| Medium | Conversion still has fallback LOB/name/default behavior; optional draft creation can use a default General Liability value. | Require authoritative selection/configuration where missing data changes insurance meaning; do not silently invent risk data. |
| Medium | Some workspaces retrieve a default page while calculating whole-pipeline metrics. | Verify pagination and use authoritative aggregate queries where full-population metrics are promised. This was not exhaustively exercised. |
| Medium | Parallel CRM.Submission and Submissions.Submission models/link tables remain. | Establish ownership and synchronization contracts before consolidation. |
| Security | Pre-existing configuration secrets require separate remediation. | Rotate exposed credentials and move secrets to appropriate secure configuration; do not reproduce them in reports. |

## Downstream review boundaries

- Lead → Account/Opportunity received the most detailed schema and implementation work.
- Opportunity → Submission draft/link handling was source-reviewed; actual conversion/draft writes were not executed in this validation pass.
- Submission → Market/QuoteRequest and proposal/authorization/binding paths were traced, with focused quote-edit protection added. This is not exhaustive connector or workflow validation.
- Existing policy creation has queued generation/binder review and certification checks. No speculative `CreatesPolicy` gate was added: queued workflow statuses must be evaluated against the actual transition semantics first.
- Enrichment, segmentation, pricing, market, forecast, and other CRM route families were inventoried/static-reviewed, not exhaustively tested.

## Validation performed

- Full solution build: passed.
- Focused Test Explorer run: **69 passed, 0 failed** across `CrmLifecycleTests`, `CrmSchemaSqlIntegrationTests`, `SubmissionProposalWorkflowTests`, `CrmResourceBoundaryTests`, and `SaasTenantSecurityTests`.
- Read-only SQL tests passed for active Lead status resolution, rejection of foreign-category/unconfigured statuses, all mapped ownership query schemas, and sampled real resource ownership.
- Behavioral regressions cover field preservation, 200-character validation, tenant/parent ownership rejection, body upsert ownership, forged conversion actor replacement, quote route-parent mismatch, and generic edit selection/binding bypasses.
- `git diff --check`: passed.

No browser interaction, full test suite, carrier communication, database-mutating conversion/bind/policy scenario, or historical data repair was performed. Restart a running application to apply changes that Hot Reload cannot accept; the fresh solution build succeeded.
