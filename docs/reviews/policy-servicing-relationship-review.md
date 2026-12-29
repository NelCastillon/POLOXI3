# Policy servicing relationship and action review

## Scope

Initial cross-module review of /policies and related detail, endorsement, checking, certificate, cancellation/reinstatement, non-renewal, document and compliance routes. Existing changes from prior CRM/submission work were preserved. This is a staged review and targeted implementation, not certification that every policy action works.

## Table-first evidence

Read-only inspection of AmsPoloxi confirmed Policy.PolicyCancellation (including PolicyTransactionId), NonRenewal, PolicyCheck, PolicyCheckItem, PolicyCheckDiscrepancy, PolicyTerm and PolicyTransaction keys, tenant columns and soft-delete fields. Submissions.BoundPolicy remains the insurance policy master. Compliance.PolicyDocument and its audiences/acknowledgements concern governance policies and must not be silently treated as insurance-policy compliance evidence.

No new table, seed or operational data write was necessary or executed. Existing ownership maps were extended, not duplicated into a new subsystem.

## Implemented

- Extended global authenticated tenant/resource boundaries to cancellation, non-renewal, policy checking and lifecycle controllers. Foreign/missing IDs return NotFound, including administrator requests.
- Added same-tenant parent lookups for servicing records and optional linked insurance policies. Legacy standalone records with genuinely null PolicyId remain supported.
- Check items supplied with discrepancies must belong to the requested check. Nested check records require an active same-tenant check.
- Lifecycle term, parent transaction and superseded transaction references are checked against the supplied policy where present.
- Policy checking, cancellation and non-renewal create/update/status/activity/archive operations stamp authenticated audit user IDs rather than trusting body/query IDs. Caller-supplied display names remain a separate audit-hardening item.
- Removed PolicyLifecycleController's Development-authentication manage-permission bypass. Creation clears caller-supplied approval/issuance actors.
- Replaced fabricated PolicyComplianceDetail requirements, owners, evidence, dates and statuses with real tenant policy checks and database-configured status labels. The page explicitly identifies this as verification, not a complete regulatory assessment. Empty/load-error states are handled, KPI status filters derive from configuration, and policy-detail navigation retains policyId.
- Endorsement wizard retains the saved draft ID and refreshed detail before attempting submit, preventing duplicate draft creation when submit/configured-transition resolution fails and the user retries.
- Cancellation action menu now checks terminal state and request type before offering workflow execution, matching the intent of visible action guards. This is not a replacement for backend transition enforcement.
- Signature-request success text explicitly states that email was queued and no signing envelope/session was created; a real e-sign workflow is not implemented by that action.

## Validation

- Solution build passed.
- All 129 API tests passed, including seven new policy resource/parent/actor cases.
- ResourceOwnershipQueries_MatchActualSchemaAndReturnTenantAndParent passed against the actual database, exercising every resource enum lookup including seven new policy kinds.
- An additional focused policy application terminal test run was canceled; no result is claimed for that run.
- No browser, carrier, SQL lifecycle mutation or concurrency verification was performed.

## Continuation implementation

- CertificateWorkflowController now enforces existing policy view/manage permissions on every endpoint and stamps authenticated actors. Ownership boundaries validate referenced certificates, holders and policies.
- Governance document/audience IDs are tenant- and parent-checked. Optional compliance and acknowledgement list queries are constrained to the authenticated tenant; mutation actors no longer come from caller IDs. Acknowledgement writing and specialized governance capability permissions are still separate requirements.
- Lifecycle creation supports CancellationId and atomically links an unlinked matching-policy/type request. Completion synchronizes linked cancellation status in the lifecycle transaction. Legacy standalone completion is rejected without a completed linked transaction.
- Cancellation/reinstatement issuance or completion requires linked evidence and a carrier transaction reference; reinstatement requires a cancelled policy. These checks do not certify arbitrary evidence authenticity.
- Lifecycle document links validate DMS tenant and policy/transaction ownership and write the existing Policy.PolicyDocumentLink table. Fabricated historical cancellation dates at intake were removed.
- Cancellation Center prepares linked lifecycle drafts. Policy Detail cancel/reinstate actions now create drafts and do not locally claim coverage is cancelled/active before completion.
- Latest solution build passed; 134 API tests and the enum-wide live ownership/schema test passed. No new table or seed was needed.

## Remaining prioritized gaps

### Latest completion pass

- Added authenticated personal governance acknowledgment writing and explicit read-version confirmation on the policy document page. Persistence checks published/active document, active same-tenant user, and direct User or active/effective Role audience membership. It stamps tenant, actor, timestamps and IP server-side and reuses an existing active acknowledgment under document and acknowledgment locks. This is not on-behalf acknowledgment or insurance carrier confirmation.
- Verified acknowledgment audit fields, role membership fields and absence of a document/user unique index against the actual database. No schema, seed or operational data write was executed during verification. Transactional idempotency is implemented but has not been demonstrated by concurrent SQL execution.
- Pending and acknowledged queries now exclude deleted acknowledgments and constrain audience/user relationships to the document tenant while retaining genuine historical null-tenant acknowledgments. Role audience expansion and summary query consistency remain open.
- Legacy register cancellation now creates an intake request without changing insurance policy/submission status or inventing a completed cancellation date. Confirmation and response explain that coverage remains unchanged. It does not yet atomically create a linked lifecycle draft or repair historical standalone records.
- Cancellation reads expose the existing PolicyTransactionId. Preparing an already-linked request navigates back to the policy workspace rather than attempting another draft. This is retry convergence, not a transaction-specific evidence editor.
- Release solution build passed. All 136 API tests passed, including two new acknowledgment identity/foreign-document cases. Debug build was blocked by running Ams.Worker (27100) DLL locks and restart-required Hot Reload changes; the Worker was not terminated.
- Added Draft-only evidence/reference update contracts and authenticated policy-manage API. Existing persistence now locks the active parent policy and transaction, validates configured document role and DMS policy/transaction ownership, reuses active links and stamps audit fields without advancing status or changing coverage.
- The native evidence editor is reachable at `/policies/lifecycle`, with a Policy Lifecycle sidebar entry. Cancellation Center navigates new and already-linked drafts to this route with dynamic policy context. Documents and roles come from backend database lookups; no operational choices are fabricated. The previously unused workbench now has scoped full-width responsive styling.
- Latest solution build passed; all 21 PolicyLifecycleServiceTests passed (including ten evidence validation/normalization cases), and all 136 API tests passed. No browser, carrier or mutating SQL validation is claimed. Safe SQL concurrency fixtures and full browser/action verification remain incomplete.

1. Execute cancellation/lifecycle synchronization and Draft evidence editing against isolated SQL and browser fixtures; transaction-specific retry selection beyond policy filtering remains open. The policy-register Cancel Policy action no longer claims cancellation, but atomic lifecycle linking and historical standalone records still need convergence. Future-effective cancellation scheduling, complete state-machine rules and carrier evidence authenticity are not yet implemented.
2. Add explicit capability permissions to policy-check/cancellation/non-renewal endpoints; current additions establish tenant/parent integrity, not a new fine-grained authorization model. Validate all actors/display names from authoritative identity.
3. Execute certificate generation/delivery/renewal flows and verify template-version and holder relationships inside repository transactions, not only the API ownership filter.
4. Add specialized governance read/manage permissions and audience-management target validation. Personal acknowledgment writing now validates User/Role audience eligibility; verify its persistence, concurrency and version behavior against isolated SQL fixtures. Role pending-list expansion and summary consistency still need completion.
5. Enforce full relationship consistency in repository transactions, not only API filters: account/quote/policy alignment, lifecycle document tenant and policy-line membership, and race-safe checks against active parents. Current separate lookups do not prove every cross-reference belongs to the same policy/account.
6. Lifecycle issuing/completion paths need current-policy-state checks, authenticated approval eligibility, consistent version snapshots/current-version links and cancellation/reinstatement preconditions. Removing supplied actors does not by itself establish these gates.
7. Lifecycle-to-DMS linking is implemented; complete general policy upload context, archive confirmation and document linking for other source entities such as endorsements.
8. Rewrite currently shares endorsement navigation and may lose rewrite intent. Real e-signature integration, unsupported exports and schedule drill-down query handling need follow-up.
9. Verify all /policies register/detail actions, KPI filters, certificate View Policy links, non-renewal notifications/remarketing and every destructive confirmation in browser tests. Retain dynamic selected-policy IDs; no hardcoded operational fixtures.
10. Policy compliance detail now displays actual verification checks only; it is not a new general compliance requirement engine. Existing policy-detail compliance data and all evidence/acknowledgement projections still require source tracing.
11. No Playwright/package browser harness was found by workspace search. Full browser/action verification, carrier integration, SQL mutation and concurrency execution remain incomplete; build/API tests do not substitute for them.

## Architectural direction

Keep policy servicing tied to authoritative insurance policy/term/version records and tenant scope. Use existing workflow configuration and transaction tables first. If a verified requirement requires a new table, include TenantId, CreatedDateUtc, CreatedByUserId, ModifiedDateUtc, ModifiedByUserId and IsDeleted, with synchronized relationships, constraints, API contracts and UI validation. No such schema extension was justified by this initial pass.
