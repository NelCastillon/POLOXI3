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

## Remaining release gates

1. Audit every controller, repository, document/storage operation and ID-only lookup for tenant ownership and module-specific authorization. Controller-level ownership checks do not replace tenant predicates in persistence.
2. Complete restartable tenant provisioning: administrator, roles, defaults, coverage catalog, AI configuration, workflow configuration and verification. Existing creation initializes only part of the required configuration.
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

External API consumers must obtain valid bearer credentials; spoofable acting-user headers are no longer an authentication mechanism. Deploy compatible API and Web changes together. Establish production key storage and authentication bootstrap procedures before rollout. Preserve tenant isolation and explicit approval for operational changes; do not invent tenant configuration or operational data.
