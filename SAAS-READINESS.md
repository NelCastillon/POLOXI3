# Multi-tenant SaaS readiness

## Status

Security hardening is in progress. This is not a production-readiness certification. Billing remains outside the agreed scope. The existing shared-database, tenant-scoped isolation model is retained.

## Implemented controls

- API-issued protected, 30-minute bearer credentials after password/MFA authentication. API requests revalidate active tenant, active user, roles and permissions from the database.
- Authenticated API fallback policy; explicit platform administration policy; restricted registration and tenant-bound role assignment.
- Global tenant argument/body checks, including nullable tenant identifiers. These checks do not resolve resource ownership for ID-only endpoints.
- Blazor API clients use an outer circuit-scoped credential handler with pooled HTTP transport. Authorization is applied to individual requests, not shared default headers.
- Account reads, contacts and delete actions check authenticated resource ownership; account mutations require management permissions. Delete audit identity comes from authenticated claims.
- Lead-scoring real-time group membership checks authenticated tenancy. The client supplies bearer credentials; query-string credentials are accepted only on the lead-scoring hub path.
- MFA consumption uses a single conditional SQL update bound to tenant, challenge and user, unconsumed state, expiration and attempt limit. Only one successful consumption can proceed to login success.
- Submission market dispatch, API rating, proposal delivery and policy generation claim queries require an active, nondeleted tenant with Active status. Inactive tenants retain queued work without new claims or attempt increments at these boundaries.
- Rating connector loading requires active same-tenant connectors. Proposal delivery requires same-tenant active providers, and package quotes are owned through the dispatch submission because the Quote table has no TenantId column.
- New tenant records remain inactive with Provisioning status. Creation validates schema lengths and shared isolation; audit identity comes from the platform administrator.
- Platform-admin readiness reporting checks current administrator credentials/role, profile, branch, normalized document relationships, mapped coverage and bind configuration. Activation checks these prerequisites in a serializable transaction; Provisioning cannot bypass approval through suspension, and terminated tenants cannot reactivate.
- The provisioning wizard no longer fabricates completion, retries, domain verification or draft persistence. Only persisted tenant creation is marked complete; other operations remain visibly incomplete.
- Public onboarding requests, single-use email verification and platform-admin review have persisted status/history records. Verification codes expire after 30 minutes; request rows store SHA-256 digests. Verification and approval do not create tenants, users or grant access. Generic request auditing excludes this controller to avoid recording verification codes.
- Public submission and verification endpoints have a per-process, connection-IP limit of five requests per ten minutes. System-admin review is discoverable at `/platform/tenants/onboarding`; public forms are `/signup` and `/signup/verify`. Signup remains disabled until the explicit database configuration below is set.

## Remaining release gates

### Latest control-plane review

- Fifteen additional platform-only API controllers now require the explicit `PlatformAdmin` policy: plans, subscriptions, deployments, regions, domains, quotas, feature catalog, jobs, events, usage, SLA definitions and system logs. This prevents ordinary authenticated tenant access and allows authorized platform cross-tenant operations. Tenant-facing branding and alerts were not blanket-restricted.
- Tenant registry updates validate existing schema constraints, enforce shared isolation and persist authenticated modification identity. Directory pagination is bounded and deterministically ordered. Legal-name aliases come from `Agency.Profile`; tenant IDs and aliases are displayed/searchable. The directory includes a provisioning KPI and distinguishes onboarding review from tenant provisioning.
- First Agency's absence is **not yet established**. `Core.Tenant` is the directory source and excludes deleted records; profile edits overwrite its display name. Approved onboarding requests do not create tenants. Configured SQL authentication and Windows authentication both failed against `Ams3` during this review. No agency was inserted, restored, merged or renamed and no reconciliation migration was applied. Verify `Core.Tenant`, `Agency.Profile` and `Core.TenantOnboardingRequest` with a working authorized connection before repair.
- These changes are hardening, not completion of all SaaS release gates. Restartable provisioning/invitations, tenant-facing ID ownership, session revocation, distributed abuse controls, deployment recovery and browser/load validation still require implementation and verification.
- Validation: full solution build succeeded and 67 focused SaaS security, onboarding, platform subscription, registry validation and presentation tests passed. These tests do not validate live SQL execution of the new legal-name projection, browser appearance or complete production provisioning.

1. Audit every controller, repository, document/storage operation and ID-only lookup for tenant ownership and module-specific authorization. Controller-level ownership checks do not replace tenant predicates in persistence.
2. Complete restartable tenant provisioning: administrator invitations, roles, approved configuration template, coverage catalog, AI configuration, workflow configuration and verification. New creation does not provision these records. Public request/email verification/platform review are implemented, but approved requests are not yet connected to tenant provisioning or administrator invitations. First Agency is authorized as a review source, not automatically approved for wholesale copying. The live database lacks Submissions.EnsureTenantBindWorkflowConfiguration despite the historical migration ledger entry; reconcile that schema drift before activation. Readiness checks are safeguards, not a complete onboarding acceptance checklist.
3. Audit remaining worker families and integrations for active-tenant lifecycle, ownership, idempotency and fair per-tenant resource limits. The four hardened submission claim boundaries do not cancel calls already in flight or prevent suspension after a claim; validate and implement that lifecycle separately.
4. Configure persistent, protected and shared Data Protection keys for production replicas. Validate restart/rotation and disaster recovery; do not rely on local ephemeral keys.
5. Implement session revocation/security stamps and appropriate expiration/revalidation UX. Current credentials expire without refresh; long-lived circuits and hub connections need lifecycle validation.
6. Add authentication rate limits, distributed abuse controls, production proxy/TLS configuration and security telemetry. Redact credentials, especially hub query tokens, in infrastructure logs.
7. Verify callbacks, integration credentials, external identifiers and storage paths cannot cross tenants.
8. Exercise real HTTP authentication, suspended tenants/users, role changes, token expiration, concurrent MFA, real-time reconnect and two simultaneous browser circuits in staging.
9. Verify tenant-aware backup/restore, migration recovery, monitoring, load isolation and incident response before production rollout.

## Validation scope

The solution build passed. The API suite passed 58 tests, and all eight focused worker-boundary/credential-forwarding tests passed. Credential forwarding tests exercise distinct authentication-provider instances without HTTP context; account tests exercise foreign-record denial and authenticated delete identity; hub tests reject foreign-tenant groups. Six worker source-contract tests guard lifecycle predicates and tenant relationships. The relevant ownership columns were verified against SQL Server. These tests do not execute worker claim SQL or certify concurrent claims, browser sessions, concurrent MFA against SQL Server, production key management or all application modules.

## Deployment prerequisites

Latest onboarding safeguard validation: solution build passed; all eight TenantOnboardingSafetyTests passed. The readiness SQL executed read-only against First Agency and reported the missing bind configuration procedure. These validation/source-contract tests do not prove SQL lifecycle concurrency, public verification, administrator invitation delivery or completed tenant provisioning.

Latest public onboarding validation: migration `0377_Tenant_Onboarding_Requests` / source `0186` applied and rerun idempotently. All 12 onboarding tests and all 63 API tests passed. The SQL lifecycle test exercised expiry, single consumption, verified-only review, duplicate-review rejection, transition history and no tenant creation within a rollback-only transaction. It left no requests behind. It does not prove concurrent requests, email delivery, browser interaction, HTTP middleware throttling or approved-template provisioning.

## Public onboarding configuration

In `Core.ConfigurationSetting`, set the unique nondeleted global (`TenantId IS NULL`, `ScopeCode = Platform`) records only after platform ownership and the deployment origin are approved:

- `Onboarding.NotificationTenantId`: an explicitly chosen active platform-owned tenant GUID for request and notification ownership. It is not the requested agency's future tenant ID. Do not select an unrelated customer tenant.
- `Onboarding.PublicOrigin`: the trusted HTTPS Web origin, with no credentials, path, query or fragment. Verification emails link to `/signup/verify`; codes are pasted into the form rather than included in URLs.

Both values are intentionally unset. An active global Email delivery provider and the active global `TENANT_ONBOARDING_VERIFY` email template are also required. Verify actual mail delivery before enabling signup. Notifications contain the verification code for delivery: restrict notification/body access and exclude codes from logs and analytics. Expired requests currently require a new request; resend, deduplication, retention and distributed abuse controls remain release gates. Blazor Server calls share the server's connection IP at the API; the current limiter is not browser-specific or distributed and may throttle unrelated users. Implement trusted edge/Web abuse controls before public launch.

External API consumers must obtain valid bearer credentials; spoofable acting-user headers are no longer an authentication mechanism. Deploy compatible API and Web changes together. Establish production key storage and authentication bootstrap procedures before rollout. Preserve tenant isolation and explicit approval for operational changes; do not invent tenant configuration or operational data.
