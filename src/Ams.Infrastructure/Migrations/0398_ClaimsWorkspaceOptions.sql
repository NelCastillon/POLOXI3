WITH Tenants AS
(
	SELECT TenantId FROM Core.Tenant WHERE ISNULL(IsDeleted, 0) = 0
	UNION
	SELECT TenantId FROM Claims.Claim WHERE IsDeleted = 0
)
INSERT Claims.ClaimOption (ClaimOptionId, TenantId, OptionGroupCode, OptionCode, DisplayName, IsDefault, IsActive, SortOrder, CreatedDateUtc, IsDeleted)
SELECT NEWID(), t.TenantId, o.GroupCode, o.Code, o.Label, 0, 1, o.SortOrder, SYSUTCDATETIME(), 0
FROM Tenants t
CROSS JOIN (VALUES
	(N'CauseOfLoss', N'SlipFall', N'Slip & Fall', 10), (N'CauseOfLoss', N'Collision', N'Vehicle Collision', 20),
	(N'CauseOfLoss', N'Fire', N'Fire', 30), (N'CauseOfLoss', N'Water', N'Water Damage', 40),
	(N'CauseOfLoss', N'Theft', N'Theft', 50), (N'CauseOfLoss', N'WindHail', N'Wind/Hail', 60),
	(N'CauseOfLoss', N'EmployeeInjury', N'Employee Injury', 70), (N'CauseOfLoss', N'ProductDefect', N'Product Defect', 80),
	(N'CauseOfLoss', N'ProfessionalNegligence', N'Professional Negligence', 90), (N'CauseOfLoss', N'Other', N'Other', 100),
	(N'CatEventType', N'Hurricane', N'Hurricane', 10), (N'CatEventType', N'Wildfire', N'Wildfire', 20),
	(N'CatEventType', N'Hailstorm', N'Hailstorm', 30), (N'CatEventType', N'WinterStorm', N'Winter Storm', 40),
	(N'CatEventType', N'Flooding', N'Flooding', 50), (N'CatEventType', N'Tornado', N'Tornado', 60),
	(N'CatEventType', N'Earthquake', N'Earthquake', 70), (N'CatEventType', N'Tsunami', N'Tsunami', 80),
	(N'CatEventType', N'Other', N'Other', 90),
	(N'CatSeverity', N'Critical', N'Critical', 10), (N'CatSeverity', N'High', N'High', 20),
	(N'CatSeverity', N'Medium', N'Medium', 30), (N'CatSeverity', N'Low', N'Low', 40),
	(N'CatDamageRange', N'Under10k', N'< $10K', 10), (N'CatDamageRange', N'10kTo50k', N'$10K - $50K', 20),
	(N'CatDamageRange', N'50kTo100k', N'$50K - $100K', 30), (N'CatDamageRange', N'100kTo500k', N'$100K - $500K', 40),
	(N'CatDamageRange', N'Over500k', N'> $500K', 50), (N'CatDamageRange', N'Unknown', N'Unknown', 60),
	(N'FollowUpSnoozeReason', N'Insured', N'Waiting on insured', 10), (N'FollowUpSnoozeReason', N'Carrier', N'Waiting on carrier', 20),
	(N'FollowUpSnoozeReason', N'Medical', N'Waiting on medical records', 30), (N'FollowUpSnoozeReason', N'Legal', N'Waiting on legal', 40),
	(N'FollowUpSnoozeReason', N'Investigation', N'Pending investigation', 50), (N'FollowUpSnoozeReason', N'Scheduled', N'Scheduled follow-up', 60),
	(N'FollowUpSnoozeReason', N'Other', N'Other', 70),
	(N'FollowUpOutcome', N'Resolved', N'Resolved - closing', 10), (N'FollowUpOutcome', N'FollowUp', N'Follow-up again', 20),
	(N'FollowUpOutcome', N'Waiting', N'Waiting on response', 30), (N'FollowUpOutcome', N'Escalated', N'Escalated', 40),
	(N'FollowUpOutcome', N'Voicemail', N'No contact - voicemail', 50), (N'FollowUpOutcome', N'Other', N'Other', 60)
) o(GroupCode, Code, Label, SortOrder)
WHERE NOT EXISTS
(
	SELECT 1 FROM Claims.ClaimOption x
	WHERE x.TenantId = t.TenantId AND x.OptionGroupCode = o.GroupCode AND x.OptionCode = o.Code
);