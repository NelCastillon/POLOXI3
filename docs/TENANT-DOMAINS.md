# Tenant custom domains

## What the page does

The platform domain workspace registers agency-owned hostnames, presents public-DNS ownership instructions, checks TXT ownership, maintains a primary registry hostname, and stores optional HTTPS redirect configuration. Registration does not change application authentication, route traffic, deploy redirect rules, or issue certificates.

The authoritative table is `AmsPoloxi.Core.TenantDomain`. No schema migration or fabricated operational seed data was added. `Notes` and `ModifiedByUserId` are not present in this table. Mutations record user attribution in `Audit.AuditLog`; primary switching synchronizes `Core.Tenant.PrimaryDomain` in a serializable transaction.

## Ownership

Publish a TXT record at `_ams-verification.<registered-hostname>` containing the exact verification token shown on the page. Verification checks the returned record owner, TXT record type and token. CNAME aliases and unrelated TXT answers do not establish ownership. New domains cannot be registered as primary. Primary changes and Azure registration recheck DNS ownership; a historical `Verified` value alone is not sufficient evidence.

The default DNS-over-HTTPS JSON resolver is `https://dns.google/resolve`. Override `TenantDomains:Dns:ResolverUrl` with a trusted HTTPS resolver implementing the same JSON response format. Resolver URLs cannot contain credentials, query parameters or fragments. Failed lookups do not mark the domain verified or change TLS state.

## Azure integration: configuration required

This implementation targets Azure Front Door Standard/Premium. Direct App Service bindings and Front Door Classic are not implemented.

Configure the API host through environment variables or your deployment configuration:

- `TenantDomains__Hosting__Provider`: `AzureFrontDoor`
- `TenantDomains__Hosting__ResourceId`: the existing Front Door **profile** resource ID, ending in `/providers/Microsoft.Cdn/profiles/<profile-name>`
- `TenantDomains__Hosting__DnsTarget`: the actual existing Front Door endpoint hostname
- `TenantDomains__Dns__ResolverUrl`: optional trusted DNS-over-HTTPS JSON resolver URL

Authentication uses Azure.Identity `DefaultAzureCredential`: managed identity in Azure, developer identity locally. Grant only the custom-domain read/write operations required on the configured profile. Do not put Azure credentials in application configuration.

Without valid hosting configuration, the UI reports `Not configured` and Azure registration is disabled. Status reads never call Azure or report fabricated certificate readiness in this state.

With configuration, the explicit confirmed Azure registration action creates a deterministic custom-domain resource with managed-certificate settings after a fresh ownership check. The UI returns Azure domain-validation and deployment state, along with Azure's `_dnsauth` validation token when available. Deployment state is not proof that a certificate is active.

## Required before directing customer traffic

1. Configure an existing Front Door profile and correct managed-identity RBAC.
2. Publish the ownership TXT record and complete application verification.
3. Explicitly register the hostname in Azure and publish the Azure validation TXT record.
4. Associate the hostname with the correct existing Front Door route and origin; validate tenant-specific routing and authentication isolation.
5. Configure DNS to the real endpoint and confirm managed HTTPS in Azure.
6. Apply any desired redirect as an Azure route rule; the stored URL is configuration only.

No Azure deployments, live hostname bindings, DNS changes, route associations, or certificate issuance were executed during implementation. No resources were discoverable through the available Azure connection. These infrastructure steps are release prerequisites, not completed features.

Removing a registration is a confirmed local soft delete, not deletion of Azure infrastructure. Primary domains cannot be removed until another verified hostname is selected. Remove any Azure binding separately before releasing DNS to prevent dangling-domain takeover risks.

## Validation

Focused tests cover hostname/IDN normalization, redirect restrictions, exact TXT ownership checks, unconfigured Azure behavior, source-level transaction/tenant boundaries, and premium native UI structure. They do not certify real Azure routing or managed certificate issuance. Browser light/dark visual inspection and end-to-end DNS/Azure integration testing remain deployment validation tasks.
