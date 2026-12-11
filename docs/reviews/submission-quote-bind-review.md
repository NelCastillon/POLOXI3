# Submission, quote, and bind relationship review

## Scope and evidence

Targeted source review of submission registers/detail, quote register/detail/comparison, submission controller/service/repository, and shared bind request dialog. Read-only inspection of AmsPoloxi confirmed Submission, Quote, SubmissionMarket, PolicyBindTransaction, BoundPolicy and PolicyBindStatus lifecycle columns. Existing status configuration provides terminal and policy-creation flags; no new table, seed, or operational data write was needed or executed.

## Implemented corrections

- Declining a quote no longer calls submission-wide decline. The quote update reads existing terms before submitting a status change, preserving pricing, coverage, fees, commission, documents and response metadata. Existing selected/bound quote edit restrictions remain in force.
- Selecting a quote no longer first rewrites its pricing/status with a partial payload. Confirmation text describes selection rather than quote-request creation.
- Quote update and selection stamp authenticated actors in the controller; selection explicitly checks tenant access.
- Quote register honors submissionId query context and initializes its current user. Submission detail recognizes tab=quotes.
- Quote detail and submission-register bind handoffs preserve submission context through the existing proposal workflow instead of opening an unfiltered bind center.
- Quote comparison continuation handlers are awaited and report failures. Labels no longer claim these actions bind coverage. The unsupported PDF export no longer reports success.
- Bind request dialog no longer supplies approval/binding actors or a final premium for a non-policy-creating request. The API already strips client approval actors.
- Submission decline and quote selection now use locked transactions, tenant-qualified submission checks, and existing bind-status configuration to reject changes while an unresolved/policy-creating bind or bound policy exists. Selected quote eligibility no longer includes Bound.
- Added a controller regression test for forged quote update/selection actor IDs.
- Bind creation now takes the submission lock before bind-record locks and rechecks selected, unexpired, bindable quote eligibility and carrier identity inside its transaction. Account and carrier ownership are checked against active same-tenant records, including direct binds. Existing bound policies and policy-creating active binds prevent duplicate creation.
- Missing submission/quote parents are persisted as SQL NULL, matching the database schema, rather than fabricated empty GUIDs.
- Service validation rejects empty tenants and nonpositive final premiums before persistence; four regression cases cover these guards.
- Approval requests and decisions now run atomically with bind-row locks. Active tenant users are required; assigned approvers must match the decision actor, and neither the approval requester nor original bind requester may decide their own approval. Decisions require current PendingApproval state and an active configured transition. Rejection clears stale approval metadata. The request endpoint rejects missing authenticated actors.

## Validation and limitations

The latest solution build passed. All 122 API tests passed through Visual Studio, including forged quote actor and missing approval requester tests. Eight new approval service tests passed for self-approval, original bind requester, wrong assignee, stale state, invalid decision, valid assigned/unassigned decisions, and self-assignment. The previous focused Release application/schema run passed 47 tests; it predates the approval changes. Earlier build/discovery obstacles were superseded by successful build and test runs.

This is a targeted implementation, not a completed all-button certification. Browser testing, full lifecycle mutation tests, carrier integration tests, concurrent bind/selection tests, and exhaustive action inventory remain outstanding. New SQL guards were checked against live metadata but have not been execution-tested. Existing runtime schema-ensure paths were not invoked for read-only inspection.

## Remaining review items

- Exercise quote decline/selection with multi-market submissions and existing line terms, including stale/concurrent edits and reselection of previously Not Selected quotes.
- Execute concurrent selection/decline/bind/confirmation tests. Bind creation now shares submission-first lock ordering with selection and decline, but full cross-handler race guarantees are not yet execution-tested.
- Execute approval SQL mutation/concurrency tests and align UI approval affordances. Unassigned approvals retain existing endpoint authorization; no bind-specific approval permission was found in the live catalog. A dedicated manager/approval permission policy remains a separate unresolved authorization requirement rather than an invented role check.
- Direct bind creation still has distinct configured policy-source semantics; review its initial-status/confirmation path separately from submission-backed Draft requests. Final premium reconciliation and later payment/confirmation updates need additional coverage.
- Live policy-source configuration confirms legitimate no-submission paths (Imported, AlreadyBound, BOR and other existing-policy sources). They were not globally forced into the submission-backed Draft flow. Review direct confirmation/approval/payment requirements per source before tightening this behavior.
- Review unsupported Bind Center exports, comparison recommendation/readiness heuristics, and all query-driven route reuse.
- Proposal workflow is an existing contextual handoff, not a new requirement that every bind must have a proposal. Independently authorized binds must remain possible through supported backend workflows.
- Earlier Account/Contact/Opportunity changes now compile and their focused schema/API tests pass; their documented unfinished actions and browser verification remain outstanding.
