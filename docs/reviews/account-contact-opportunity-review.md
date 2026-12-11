# Account, Client/Contact, and Opportunity relationship review

## Scope and evidence

Reviewed `/accounts`, `/accounts/{id}` and related pages, `/client/contacts`, Contact 360, `/crm/opportunities` and Opportunity detail/new pages, plus related controllers, repositories, and Submission handoffs. This is a staged review and correction pass, not a claim that every action has been implemented or browser-tested.

Database inspection was read-only against the configured SQL Server. Existing `Client.AccountContact`, `Client.AccountRelationship`, `Client.AccountHierarchy`, `Client.AccountStakeholder`, and `CRM.Opportunity.PrimaryContactId` support these relationships already. No new table, seed, schema mutation, or historical repair was necessary for the corrections below.

## Verified corrections

- Contact ID endpoints, workflow-event endpoints, and by-account reads now pass through the resource ownership filter. Referenced accounts and parent contacts must belong to the authenticated tenant. Contact actors are stamped from authentication.
- Account note IDs and referenced accounts receive the same ownership checks. Note creation stamps the authenticated actor and validates required text and the database's 50-character note type limit.
- Account 360 New Opportunity navigates to the actual Opportunity creation page with `accountId`, rather than opening campaign enrollment.
- Opportunity creation accepts the originating account; accounts outside the initial list are fetched explicitly and tenant-checked.
- Account 360 New Quote was renamed New Submission and opens the actual submission wizard with account context. This does not create an empty quote or bypass quote-request/binding lifecycle.
- Account 360 contact edits preserve billing, portal, preferred communication, service flags, contact type, and status instead of clearing unrelated fields or reactivating contacts. The Primary control now maps to the existing key-contact flag instead of conflating billing/service roles.
- Account 360 account edits preserve the actual owner and parent relationship, which the previous partial request omitted.
- Account contacts include existing active same-tenant AccountContact links as well as direct Contact.AccountId associations, without duplicate rows. Primary account data remains unchanged.
- Account 360 Add Note persists through the existing note API instead of always returning an unavailable-endpoint error.
- Opportunity Competitors and Workflow tab blocks are no longer nested under the Activity tab and can render independently.
- The account relationship page no longer labels arbitrary accounts as Related; it includes persisted active relationship records and known hierarchy links.

## Findings corrected during review

The initial source-search finding that `GET api/opportunities` was missing was incorrect: the method exists at the bottom of the controller. A duplicate added during implementation was removed. Build and routing regression coverage confirm the original endpoint remains available.

The Opportunity backend already rejects Closed Won unless an Opportunity-linked bound policy exists. List-stage changes therefore do not bypass that persistence rule. The UI's account-policy eligibility display still needs alignment, but is not evidence that the server permits premature binding.

## Remaining action and relationship gaps

| Priority | Area | Verified issue / required next work |
| --- | --- | --- |
| High | Account 360 | Activity, compose communication, FNOL, campaign enrollment, relationship linking, submission modal save, communication-open update, and some activity/relationship deletion handlers remain unavailable-endpoint stubs. Replace them using verified APIs and real configuration; do not report them as working. The header submission action now uses the real wizard, but the separate modal still needs replacement. |
| High | AccountViews routes | Legacy `/accounts/{id}/contacts`, `/relationship-map`, and `/relationships2` implementations contain fabricated/in-memory rows and success-only actions. Replace with authoritative API-backed screens; do not mistake these for the corrected Account 360 contacts projection. |
| High | Contact deletion | Account 360 Delete Contact still deletes the global contact, not just its account link. Define and implement unlink vs delete semantics, protect linked opportunity/proposal/insured records, and synchronize AccountContact soft deletes. |
| High | Link model | Contact.AccountId, AccountContact, role flags, stakeholder records, and conversion matching are not fully synchronized. No automatic migration or broad contact/account relinking was performed. AccountContact may represent multiple account roles; do not silently reparent contacts. |
| High | Opportunity context | Opportunity primary-contact selection/link eligibility, Lead.AccountId consistency, and tenant ownership of related references need deeper mutation tests. Current fixes do not expose a complete relationship editor. |
| High | Lead conversion | Broad name/email/phone account matching and tenant-wide contact reuse remain unresolved, as described in the CRM review. |
| Medium | Opportunity display | Closed Won UI eligibility currently uses account-level policy collections and can overstate eligibility; backend enforces the actual Opportunity link. Align the UI with backend eligibility. |
| Medium | Contact actions | Portal Invite in Contact 360 sets flags/events rather than proving an invitation was sent; Sync Workflow records an event rather than proving relationship synchronization. Integrate actual invitation/sync operations or label their exact behavior. |
| Medium | Search | Contact and account-note item/count predicates differ for account-name searches; pagination totals need alignment. |
| Medium | Hierarchy | ParentAccountId, AccountHierarchy, and AccountRelationship may diverge; cycle prevention and unified authoritative hierarchy mutations need verification. The relationship page still loads a capped account list for child discovery. |
| Medium | Account 360 risk items | Generic upserts need child contact/location same-account validation and explicit handling of wrong-parent requested IDs. |
| Medium | Status | Contact status numeric fallback logic can disagree with the GENERAL catalog; align code/name persistence and remove unsupported Lead-like contact statuses after usage review. |
| Security | Related controllers | Account notes and Contacts are guarded, but this is not exhaustive fine-grained permission or resource-ownership certification across all client modules. |

## Submission ownership continuation

The previously unvalidated Submission guard changes are included in this validation pass: roots and mapped nested resources, query/body references, quote collections, and bind approvals. Quote has no TenantId, so ownership derives from its active Submission. BindApproval parents to PolicyBindTransaction. Nullable standalone bind/policy parent references are preserved and checked if populated.

## Validation

An intermediate full solution build passed and 96 focused tests passed, including read-only SQL tests of the expanded ownership map and Submission parent checks. Final validation after the account-note and relationship projection additions is recorded in the completion response. No browser tests, carrier calls, database-mutating lifecycle scenarios, new seeds, or historical repairs were executed. Existing data had no active AccountContact links to a different primary account at inspection time, so cross-account-link behavior is covered by query logic but not demonstrated by such a live fixture.
