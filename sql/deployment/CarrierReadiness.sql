-- Run on the operational database or a restricted copy. Result sets contain internal IDs; do not package the output.
SET NOCOUNT ON;
;WITH records AS (
	SELECT s.TenantId,q.SubmissionId,q.SubmissionMarketId,q.QuoteId,q.CarrierId,q.QuoteRequestId,
		   CASE WHEN c.CarrierId IS NULL THEN 'Unresolved' WHEN c.IsActive=0 THEN 'Inactive' ELSE 'Matched' END CarrierState,
		   CASE WHEN m.SubmissionMarketId IS NULL THEN 'Missing or mismatched market'
				WHEN linked.QuoteRequestId IS NOT NULL THEN 'Linked'
				WHEN q.QuoteRequestId IS NOT NULL THEN 'Mismatched request'
				WHEN candidates.Total=0 THEN 'No request'
				WHEN candidates.Total>1 THEN 'Multiple requests'
				WHEN candidates.Evidence=1 THEN 'Review exact reference'
				ELSE 'Unconfirmed parent match' END RequestState,
		   candidates.Total CandidateCount, candidates.Evidence ReferenceMatches
	FROM Submissions.Quote q
	JOIN Submissions.Submission s ON s.SubmissionId=q.SubmissionId AND s.IsDeleted=0
	LEFT JOIN Core.Carrier c ON c.TenantId=s.TenantId AND c.CarrierId=q.CarrierId AND c.IsDeleted=0
	LEFT JOIN Submissions.SubmissionMarket m ON m.TenantId=s.TenantId AND m.SubmissionId=q.SubmissionId AND m.SubmissionMarketId=q.SubmissionMarketId AND m.CarrierId=q.CarrierId AND m.IsDeleted=0
	LEFT JOIN Submissions.QuoteRequest linked ON linked.TenantId=s.TenantId AND linked.SubmissionId=q.SubmissionId AND linked.SubmissionMarketId=m.SubmissionMarketId AND linked.CarrierId=q.CarrierId AND linked.QuoteRequestId=q.QuoteRequestId AND linked.IsDeleted=0
	OUTER APPLY (
		SELECT COUNT(*) Total, COUNT(matches.RequestId) Evidence FROM (
			SELECT CASE WHEN NULLIF(TRIM(r.QuoteNumber),'')=TRIM(q.QuoteNumber) OR NULLIF(TRIM(r.CarrierReferenceNumber),'')=TRIM(q.CarrierReferenceNumber) THEN r.QuoteRequestId END RequestId
			FROM Submissions.QuoteRequest r WHERE r.TenantId=s.TenantId AND r.SubmissionId=q.SubmissionId AND r.SubmissionMarketId=m.SubmissionMarketId AND r.CarrierId=q.CarrierId AND r.IsDeleted=0
		) matches
	) candidates
	WHERE q.IsDeleted=0
)
SELECT * FROM records WHERE CarrierState<>'Matched' OR RequestState<>'Linked' ORDER BY TenantId,SubmissionId,QuoteId;

SELECT b.TenantId,b.CarrierDownloadBatchId,b.CarrierId,COUNT(i.CarrierDownloadItemId) Items,
	   COUNT(k.Code) ItemsWithCode,COUNT(DISTINCT k.Code) DistinctCodes,COUNT(c.CarrierId) CodeMatches
FROM Integration.CarrierDownloadBatch b
LEFT JOIN Integration.CarrierDownloadItem i ON i.TenantId=b.TenantId AND i.CarrierDownloadBatchId=b.CarrierDownloadBatchId AND i.IsDeleted=0
OUTER APPLY (SELECT NULLIF(TRIM(JSON_VALUE(CASE WHEN ISJSON(i.NormalizedPayload)=1 THEN i.NormalizedPayload END,'$.carrierCode')),'') Code) k
OUTER APPLY (SELECT CASE WHEN COUNT(*)=1 THEN MAX(CONVERT(char(36),x.CarrierId)) END CarrierId FROM Core.Carrier x WHERE x.TenantId=b.TenantId AND x.CarrierCode=k.Code AND x.IsActive=1 AND x.IsDeleted=0) c
WHERE b.IsDeleted=0 AND NOT EXISTS(SELECT 1 FROM Core.Carrier x WHERE x.TenantId=b.TenantId AND x.CarrierId=b.CarrierId AND x.IsDeleted=0)
  AND NOT EXISTS(SELECT 1 FROM Agency.Carrier x WHERE x.TenantId=b.TenantId AND x.CarrierId=b.CarrierId AND x.IsDeleted=0)
GROUP BY b.TenantId,b.CarrierDownloadBatchId,b.CarrierId;

SELECT TenantId,QuoteId,PolicyId,SourceCarrierId,TargetCarrierId FROM Agency.VerifiedCarrierRepair;

-- Inventory only: no endpoint values or payloads, no claim of provider readiness.
SELECT t.TenantId,
 (SELECT COUNT(*) FROM Agency.CarrierPortalLink l WHERE l.TenantId=t.TenantId AND l.IsDeleted=0 AND l.VerifiedDateUtc IS NULL) PendingReview,
 (SELECT COUNT(*) FROM Agency.CarrierPortalLink l WHERE l.TenantId=t.TenantId AND l.IsDeleted=0 AND l.VerifiedDateUtc IS NOT NULL AND l.VerifiedByUserId<>l.CreatedByUserId) ReviewedLinks,
 (SELECT COUNT(*) FROM Agency.CarrierSetting s WHERE s.TenantId=t.TenantId AND s.CarrierId IS NOT NULL AND s.IsDeleted=0 AND s.IsActive=1 AND s.IsSecret=0 AND s.SettingCode='CARRIER_RATING_API_ENDPOINT' AND COALESCE(NULLIF(s.SettingValue,''),s.DefaultValue) LIKE 'https://%') RatingSettings,
 (SELECT COUNT(*) FROM Agency.CarrierExternalConnector c WHERE c.TenantId=t.TenantId AND c.IsActive=1 AND c.IsDeleted=0 AND c.ConnectorTypeCode IN ('RatingApi','API','CarrierApi') AND c.DefaultChannelCode='API' AND c.EndpointUri LIKE 'https://%') HttpsConnectors
FROM Core.Tenant t WHERE t.IsActive=1 AND t.IsDeleted=0;
