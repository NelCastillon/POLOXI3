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

## Remaining prioritized gaps

1. Unify cancellation/reinstatement orchestration. CancellationCenter workflow statuses, generic lifecycle transactions and the policy-register Cancel Policy action can diverge. Confirm carrier evidence, effective-date semantics and PolicyTransactionId reuse before changing master policy status. UI menu guards alone do not enforce a state machine.
2. Add explicit capability permissions to policy-check/cancellation/non-renewal endpoints; current additions establish tenant/parent integrity, not a new fine-grained authorization model. Validate all actors/display names from authoritative identity.
3. CertificateWorkflowController needs a complete tenant/permission/actor review. Validate PolicyId, certificate holder and renewal schedule relationships and certificate master mutations. PolicyCertificatesController already has permission and actor checks; do not assume that protects other controllers.
4. Review governance ComplianceController ID-only document/audience operations and acknowledgement tenant scope. An acknowledgement write path was not found in initial review; confirm intended governance workflow rather than fabricating acknowledgements.
5. Enforce full relationship consistency in repository transactions, not only API filters: account/quote/policy alignment, lifecycle document tenant and policy-line membership, and race-safe checks against active parents. Current separate lookups do not prove every cross-reference belongs to the same policy/account.
6. Lifecycle issuing/completion paths need current-policy-state checks, authenticated approval eligibility, consistent version snapshots/current-version links and cancellation/reinstatement preconditions. Removing supplied actors does not by itself establish these gates.
7. Complete policy document linking/upload context and archive confirmation review. Existing Policy.PolicyDocumentLink and DMS models should be used rather than introducing a duplicate document store.
8. Rewrite currently shares endorsement navigation and may lose rewrite intent. Real e-signature integration, unsupported exports and schedule drill-down query handling need follow-up.
9. Verify all /policies register/detail actions, KPI filters, certificate View Policy links, non-renewal notifications/remarketing and every destructive confirmation in browser tests. Retain dynamic selected-policy IDs; no hardcoded operational fixtures.
10. Policy compliance detail now displays actual verification checks only; it is not a new general compliance requirement engine. Existing policy-detail compliance data and all evidence/acknowledgement projections still require source tracing.

## Architectural direction

Keep policy servicing tied to authoritative insurance policy/term/version records and tenant scope. Use existing workflow configuration and transaction tables first. If a verified requirement requires a new table, include TenantId, CreatedDateUtc, CreatedByUserId, ModifiedDateUtc, ModifiedByUserId and IsDeleted, with synchronized relationships, constraints, API contracts and UI validation. No such schema extension was justified by this initial pass.
