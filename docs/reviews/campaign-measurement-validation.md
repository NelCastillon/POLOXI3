# Campaign audience and measurement rollout

Apply and verify embedded migration `0391_Campaign_Measurement` in an isolated database before enabling tracking. The migration adds a **Campaign engagement tracking** preference option; it does not opt anyone in. Deploy the API and worker against the same database.

Set `CampaignTracking__PublicApiBaseUrl` on the worker to the public HTTPS base URL that serves the API. Set `CampaignTracking__AllowedDestinationHosts__0` (and additional indexed entries as needed) on both the API and worker to approved hostnames, without schemes or paths. Without a valid base URL, the worker does not instrument email. With no allowed destination, no tracked CTA is generated. The configured campaign landing page is the tracked CTA; links inside the plain-text message are not rewritten.

Tracking requires documented per-contact email opt-in for the separate tracking purpose and respects opt-outs. Opens and clicks are deduplicated per tracked recipient; they are not proof of human engagement. Attribution reports approved carrier commission reconciliation amounts by currency, not premium or bank deposits.

## Isolated validation checklist

1. Create a dynamic segment with saved `Status = …`, `Type = …`, and/or `Policies >= …` rules. Rules are combined with AND. Confirm Audience Studio recalculates the actual matching primary-account email contacts and rejects unsupported rules.
2. In an editable campaign linked to the segment, load matches in **Approved audience**. Confirm no approval occurs until checked contacts are explicitly approved, a changed match makes the batch fail atomically, and approval does not grant consent.
3. Use a mail sink and approved test recipients. Compare messages with and without tracking opt-in; verify the CTA redirects only to a configured HTTPS hostname and repeated requests do not increase unique counts. Verify revoking tracking consent stops new events while existing approved CTA destinations still work.
4. From **Engagement and attribution**, attribute a post-send policy from the same account with documented evidence. Confirm a second attribution for the same policy is rejected and the panel reports only approved reconciliation amounts, separately by currency.