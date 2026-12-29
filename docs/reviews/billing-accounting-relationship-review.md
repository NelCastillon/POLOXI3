# Billing and accounting relationship review

## Accounting boundaries

- Billing/AR owns customer obligations, invoices, receipts and allocation. Finance/AP owns vendor obligations and recorded disbursements. GL owns balanced journals and accounting periods.
- Agency bill and direct bill must remain distinct. Carrier-issued premiums, provider settlement and policy binding cannot be inferred from a successful UI action.
- Existing tables and financial history are authoritative. Configuration seeds may describe valid choices; operational vendors, invoices, payments, premiums and bank confirmations must not be fabricated.

## Implemented and validated

- AP payment create/update uses one serializable transaction and checks vendor/invoice ownership in the tenant. Updating Processed metadata produces zero invoice delta; void reverses exactly once. Processed/void financial details are immutable. Overpayment, negative application and void-invoice application fail instead of silently clamping.
- Existing AmountPaid baselines are preserved. Historical repeated applications are not automatically repaired without authoritative reconciliation.
- AP repository runtime schema repair and fabricated seed implementation removed. Existing table base fields were confirmed; no new table was required for this correction.
- AP API authenticates, checks finance/billing permissions and tenant scope, hides foreign records, validates route IDs and derives audit actors from claims.
- AP page filters invoices by vendor, locks financial details after processing, uses confirmed Process/Void actions and prevents processing a void payment. Ledger navigation is labeled review, not posting or settlement.
- Manual GL CanPost and transactional posting reject closed/locked periods. Existing balanced tenant GL-line validation remains.
- SQL Server LineNo identifiers escaped in invoice-line, journal-line and agency-bill journal creation/reversal queries. Live regression previously failed with syntax errors; corrected queries pass.
- Web build passed. Seventeen financial relationship/AP tests passed, including rollback-only process/resave/void/repeated-void SQL coverage. Two AP API cross-tenant boundary cases passed. No browser button matrix is claimed.

## Route inventory and review depth

### AP invoice and automatic-period continuation

- AP invoice updates now lock the authoritative invoice, preserve stored AmountPaid even when an editor sends a stale value, and prevent amount reductions below paid balance. Paid/void/vendor transitions cannot bypass linked payment history. New invoices cannot fabricate paid balances.
- AP invoice runtime schema/operational seeding removed. API tenant/finance permissions and authenticated audit actors aligned with AP payments. UI paid amount/status are read-only; Record Payment navigates to AP payments, and void/reopen shortcuts no longer manufacture balance changes.
- Period locks extended to agency-bill allocation/reversal, carrier remittance and policy-created journals, using each path's existing entry date. This does not establish end-to-end remittance/deferred posting correctness: their legacy GL account/line mappings still need alignment, and automatic-period checks need dedicated live transition tests.
- Validation: Web build passed; 17 existing financial cases and 3 AP API cases passed, then all 7 expanded AP lifecycle cases passed, including stale invoice balance preservation in a rollback-only SQL transaction.
- Refund/void now reserves capacity in the existing processor-operation table in a serializable transaction before dispatch. Currency and original charge identity come from persisted records. Unknown and failed outcomes retain capacity; automatic reversal replay is disabled, including legacy retry records. Refund amounts with excess decimal precision are rejected.
- Stripe read-only reconciliation validates reversal identity, amount and currency. Only provider-confirmed failed/canceled refunds release capacity; HTTP acceptance alone does not mean Refunded/Voided. Missing reversal IDs and unsupported provider lookups fail with actionable messages. This does not reverse local allocations or GL automatically.
- Manual posted journals have a confirmed reversal action creating an immutable offsetting journal linked by SourceEventId/ManualReversal. Duplicate requests return the same reversal. Tenant, chart ownership, balanced lines and reversal period/date are checked. Policy/source-owned journals are rejected and must use their originating workflow.
- Existing customer drafts can be finalized and unpaid manual invoices voided through authenticated API/UI actions. Persisted lines/tax/totals, payment history and tenant ownership are checked; source-owned and legacy-category invoices fail closed. VOID is database configuration in migration 0383 / script 0192. Labels and filters use returned database status names/values; aging uses due dates rather than creation timestamps. Issuance does not send email or create GL entries.
- Carrier remittance and deferred recognition GL line writes now use ChartOfAccountId, JournalEntryLineId, Memo and escaped LineNo. Deferred legacy account IDs resolve by same-tenant account code to active/postable chart accounts; missing mappings and closed periods are rejected. Deferred schedule/posting whole-operation atomicity and clamp removal remain separate gaps.
- Finance controller list/create/update actions now enforce authenticated tenant and finance permissions, matching route IDs and stored-parent tenant ownership where legacy repositories need that boundary. Audit actors come from claims. Refund/void UI notifications reflect actual provider outcome rather than unconditional success; uncertain refunds never retain an original-charge ID as a refund ID.
- Latest validation: 25 selected financial/refund-safety application tests passed, including live rollback-only journal reversal, invoice issue/void and refund-capacity rejection when a failed reservation has a null failure code; 4 API tenant-boundary tests passed, including expanded finance route checks. The running API was preserved; isolated validation output directories avoided its DLL locks. Authenticated register refresh/KPI browser harness was skipped because AMS_BROWSER_BASE_URL and genuine AMS_BROWSER_STORAGE_STATE were not provided. No production gateway credentials exist in the checked database; the reservation SQL test used rollback-only fixture records and made no provider calls. Live provider and simultaneous-dispatch tests were not performed.

| Routes | Relationship/action findings | Status |
|---|---|---|
| /billing, /finance | Module entry/navigation | Inventoried; not every action verified |
| /finance/vendors, /finance/ap-invoices, /finance/ap-invoice-lines, /finance/ap-payments | Vendor → payable → recorded payment; stored invoice payments preserved transactionally | AP payment/invoice integrity corrected; GL linkage remains |
| /billing/accounts, /billing/accounts/{guid}, /billing/payments, /billing/payment-experience | Account/invoice/payment allocation; provider operations and local payment records must reconcile | Inspected selected paths; refund/void gaps remain |
| /billing/invoices, /billing/invoice-lines | Confirmed persisted-draft issue and unpaid manual void; DB status labels | Live rollback lifecycle passed; source-owned corrections and new obligation creation remain source workflows |
| /finance/glaccounts, /finance/journalentries, /finance/journal-entry-lines | Confirmed immutable linked manual reversal and validated posting | Live reversal/idempotency passed; source-owned coordinated reversals and atomic line editor remain |
| /finance/accounting-periods, /finance/period-close, /finance/trial-balance | Period status, checklist and ledger balances | Posting guard added only to manual GL; close/reopen service enforcement remains |
| /billing/modes, /billing/credits, /billing/reconciliation, /billing/endorsement-credits | Agency/direct bill, receivable allocation and reversal, endorsement credit | Selected agency-bill SQL verified; full lifecycle pending |
| /billing/ar-aging, /billing/collections, /billing/delinquency, /billing/adjustments | AR aging, collections, delinquency and adjustments | Inventoried; end-to-end transition verification pending |
| /finance/cash-receipts, /finance/bank-reconciliation, /finance/bad-debt | Receipt application, bank evidence, write-off accounting | Inventoried; posting/reversal reconciliation pending |
| /finance/deferred-revenue, /finance/deferred-revenue-recognition | Deferred schedules/recognition journal generation | Legacy chart/line mappings corrected; whole-operation atomicity and dedicated live transition tests remain |
| /billing/milestone-billing, /billing/prebill, /billing/rate-cards, /billing/rate-card-lines, /billing/recurring, /billing/retainers, /billing/retainer-drawdowns | Engagement/milestone → billable work → invoice, retainer liabilities/drawdowns | Inventoried; action/persistence audit pending |

## Prioritized remaining integrity work

1. Add durable payment-to-GL linkage only with verified chart/category mappings and reversal rules; AP invoice balance/vendor/tenant protection is implemented. Complete negative and concurrent SQL tests for all invoice transitions.
2. Complete source-owned invoice credit/void coordination with subledger and GL. Manual persisted-draft issue/void is implemented; legacy status-category repair requires verified authoritative mappings.
3. Complete atomic header/line editing and source-owned linked reversals. Manual immutable linked reversal is implemented. Complete deferred whole-operation atomicity and remaining automatic posting period validation.
4. Validate refund reservation concurrency with real rollback fixtures and configured credentials; complete missing-ID/provider-portal reconciliation and local allocation/GL corrections. Stripe read-only status reconciliation and conservative reservation release are implemented but not live-provider verified.
5. Agency-bill reversal reporting must net original/reversal allocations and prevent duplicate reversal, with invoice/policy-term/currency consistency.
6. Verify AR/AP/GL totals, trial balance, bank reconciliation and period close from authoritative postings, including multi-tenant negative tests.
7. Review all inventoried page actions and navigation in authenticated browsers. Current scope does not establish that all billing/finance buttons work.

## Schema findings

Live Finance.ApPayment and Finance.ApInvoice contain audit/base fields but no parent foreign keys. Transactional application validation covers the corrected AP mutation path; this is not a substitute for eventual validated tenant-aware FK/index migration across all writers. No speculative constraints or new operational seeds were applied.

Authenticated browser checks are opt-in in FinancialAuthenticatedBrowserTests and deliberately exercise only register load, refresh and KPI filters. They do not establish all-button coverage or execute irreversible money movements. Supply a real authorized test session; never fabricate authentication or provider confirmations.
