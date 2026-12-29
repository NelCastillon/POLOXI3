# Renewal relationship and action review

## Scope

Staged review of `/renewals`, renewal detail and the shared renewal-retention API/persistence used by related renewal routes. Prior CRM, submission and policy changes were preserved. This is targeted implementation, not certification of every renewal page or action.

## Table-first evidence

Read-only inspection of AmsPoloxi confirmed Renewal.RetentionCase, RetentionActivity and RetentionOffer tenant keys, soft-delete fields and parent relationships. RetentionCase already contains PolicyId, AccountId, SourcePolicyTermId, RenewalOpportunityId, RenewalSubmissionId, RenewalPolicyBindTransactionId, ResultPolicyId and ResultPolicyTermId. Only activity/offer parent foreign keys were observed in the Renewal schema. Existing policy/placement references require application relationship enforcement. No new table, seed or operational data write was needed or executed during this review.

## Implemented

- Extended authenticated resource boundaries to renewal case and offer IDs, child activity/offer parents and referenced policies/accounts. Missing/foreign records return NotFound, including administrator requests. Populated source policy references require an active same-tenant parent; genuinely standalone null-policy records remain supported.
- Eligible initiation is constrained to the authenticated tenant rather than accepting an omitted tenant for cross-tenant initiation. Create, stage, activity, offer and placement audit actors are stamped from authenticated identity rather than caller IDs.
- Placement checks active tenant account and existing opportunity/submission account, tenant and opportunity consistency before reusing links. Existing transactional opportunity/submission creation remains in place.
- Case intake rejects completed Saved/Renewed claims. Stage updates lock the case and require a linked same-tenant/account result policy and result term, with next-term effective date and distinct source identity checks, before Saved/Renewed/IsSaved completion.
- Retention offer acceptance no longer automatically marks the case Saved. Acceptance is not carrier binding or renewal completion.
- Renewal detail no longer substitutes a retention case ID for a missing policy ID or sends PolicyId to a submission route. Remarket/Add Market launch or reuse actual renewal placement, reload the case and navigate with RenewalSubmissionId.
- Retention offers are no longer fabricated into carrier quotes with computed pricing/expiration dates. Quote selection navigates to the linked submission quote workspace rather than claiming local selection bound coverage.
- Local-only stage/risk/task/claim-review actions no longer show fabricated persisted success. Stage actions navigate to the existing retention center; unsupported operations explicitly explain that no change was saved.
- Dashboard offer acceptance and unsupported export messages now reflect actual behavior. Stage API errors preserve backend details. Detail refresh runs on route parameter changes.

## Validation

- Solution build passed.
- All 139 API tests passed, including three renewal root/child/offer boundary cases.
- ResourceOwnershipQueries_MatchActualSchemaAndReturnTenantAndParent passed against the actual database, including the new renewal resource kinds.
- No browser, carrier, SQL lifecycle mutation, concurrent SQL or historical repair run was performed. Compilation and boundary tests do not prove SQL mutation semantics or complete all-button behavior.

## Remaining prioritized gaps

### Configuration and synchronization continuation

- Read-only database inspection confirmed active Stage, Priority, OutreachStatus, Sentiment and ActivityType groups in Renewal.WorkflowOption; no offer-status or state-transition configuration table was observed. Case intake, stage changes and activity creation now reject values outside active tenant configuration (existing codes/display names supported).
- Confirmed automatic result-policy synchronization already exists inside PolicyCreationRepository's confirmed-bind transaction. It writes the result policy/term/bind links, completion timestamps and a renewal-bound activity. Added guards against multiple active cases for one submission, mismatched account/source term/next effective date, missing source policy and overwriting an already completed case.
- Shared RenewalOpsWorkbench now loads actual cases/activities and configured stages, reports load errors, launches real placement and directs stage/activity management to existing workflows. Random fabricated operational rows and local-only stage success were removed. This shared component change does not fix the separate stub implementations in RenewalPipeline, RenewalReviewBoard, RenewalRiskScoring, RenewalRemarketing or RenewalCampaigns.
- Latest solution build passed and all 139 API tests passed. No new mutation-specific SQL or browser tests were added or executed in this continuation. No live carrier calls, operational data repairs, new tables or seeds were performed.

1. Trace and execute every action on renewal pipeline, review board, risk scoring, campaigns, activities, remarketing, retention and shared RenewalOpsWorkbench pages. Detail risk/task actions are honest unavailable operations, not completed feature implementations.
2. Execute and validate the existing automatic result-policy/bind/source-term synchronization end-to-end. The strengthened guards do not authenticate carrier evidence or replace full bind eligibility. Existing completion timestamps and links are written by policy creation, not by retention offer acceptance.
3. Add specialized renewal capability permissions and fail-closed authenticated actor eligibility beyond tenant ownership. Caller display names remain separately untrusted.
4. Enforce DB-backed workflow option/status validation on all mutation paths and replace remaining hardcoded selectable UI values. The initial fixes do not constitute a complete renewal state machine.
5. Review offer premium/probability accumulation: draft alternatives currently modify case projections. No pricing or retention lift should be treated as authoritative carrier terms or measured probability without verified source data.
6. Make all parent/child mutations race-safe and consistently tenant-scoped in repository transactions, not only the API filter. Verify archived/deleted parents, duplicate initiation/placement and repeated completion in isolated concurrency tests.
7. Verify expiring-policy intake and manual case creation use authoritative account/policy/term snapshots, not user-entered labels where authoritative links exist. Resolve missing relationship gaps without fabricating historical operational data.
8. Implement actual exports, communication/task context and quote/requote/proposal/customer-authorization/bind handoffs where required. Renewal placement must preserve the quote-request-before-quote and confirmed-bind-before-policy lifecycle.
9. Run browser/action verification with authenticated tenant fixtures and light/dark themes. No existing browser harness has been established in this staged work.
