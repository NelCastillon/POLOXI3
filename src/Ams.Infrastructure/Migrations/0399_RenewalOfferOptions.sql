INSERT Renewal.WorkflowOption (WorkflowOptionId, TenantId, OptionGroupCode, OptionCode, DisplayName, IsDefault, SortOrder, IsActive, CreatedDateUtc, IsDeleted)
SELECT NEWID(), t.TenantId, o.GroupCode, o.Code, o.Label, o.IsDefault, o.SortOrder, 1, SYSUTCDATETIME(), 0
FROM Core.Tenant t
CROSS JOIN (VALUES
	(N'ActivityOutcome', N'Completed', N'Completed', 1, 10),
	(N'ActivityOutcome', N'Left Message', N'Left Message', 0, 20),
	(N'ActivityOutcome', N'Client Responded', N'Client Responded', 0, 30),
	(N'ActivityOutcome', N'Needs Follow-Up', N'Needs Follow-Up', 0, 40),
	(N'ActivityOutcome', N'Escalated', N'Escalated', 0, 50),
	(N'ActivityOutcome', N'Scheduled', N'Scheduled', 0, 60),
	(N'ActivityOutcome', N'Sent', N'Sent', 0, 70),
	(N'ActivityOutcome', N'No Response', N'No Response', 0, 80),
	(N'OfferType', N'Coverage Strategy', N'Coverage Strategy', 1, 10),
	(N'OfferType', N'Premium Adjustment', N'Premium Adjustment', 0, 20),
	(N'OfferType', N'Carrier Option', N'Carrier Option', 0, 30),
	(N'OfferType', N'Payment Plan', N'Payment Plan', 0, 40),
	(N'OfferType', N'Deductible Option', N'Deductible Option', 0, 50),
	(N'OfferType', N'Service Commitment', N'Service Commitment', 0, 60),
	(N'OfferStatus', N'Draft', N'Draft', 1, 10),
	(N'OfferStatus', N'Presented', N'Presented', 0, 20),
	(N'OfferStatus', N'Accepted', N'Accepted', 0, 30),
	(N'OfferStatus', N'Rejected', N'Rejected', 0, 40)
) o(GroupCode, Code, Label, IsDefault, SortOrder)
WHERE t.IsDeleted=0 AND NOT EXISTS (
	SELECT 1 FROM Renewal.WorkflowOption existing
	WHERE existing.TenantId=t.TenantId AND existing.OptionGroupCode=o.GroupCode AND existing.OptionCode=o.Code
);
