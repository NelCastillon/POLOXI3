DECLARE @groups TABLE (GroupCode nvarchar(120) PRIMARY KEY, Labels nvarchar(max));
INSERT @groups VALUES
(N'Comms.Channel',N'Email|SMS|Internal Note|Portal Message'),
(N'Comms.Priority',N'Normal|High|Urgent'),
(N'Comms.Escalation',N'Complaint|Coverage Dispute|Legal Threat|Regulatory Issue|VIP Client|Complex Situation|Other'),
(N'Comms.AppointmentType',N'Coverage Review|Renewal Discussion|Claims Follow-Up|New Business Quote|Policy Service|Audit Prep|CAT Site Visit|Welcome Call|Risk Assessment|Payment Arrangement'),
(N'Comms.AppointmentChannel',N'Phone Call|Video Call|In-Person|Email Follow-Up|SMS Reminder'),
(N'Comms.Duration',N'15 min|30 min|45 min|60 min|90 min|2 hours'),
(N'Comms.AppointmentStatus',N'Scheduled|Awaiting Confirmation|Completed|Cancelled|Rescheduled|No Answer'),
(N'Comms.AppointmentOutcome',N'Completed - Client Reached|Completed - No Decision|Rescheduled|No Answer - Voicemail Left|No Answer - No Voicemail|Cancelled by Client|Cancelled by Agent'),
(N'Comms.FollowUp',N'None|Call Back|Send Proposal|Schedule Another Meeting|Send Certificate|File Claim'),
(N'Comms.OutreachReason',N'Renewal - 90 Days|Renewal - 60 Days|Renewal - 30 Days|At-Risk / Cancellation|Non-Payment|New Business Follow-Up|Claims Follow-Up|CAT Outreach|Win-Back|Coverage Gap Identified|Audit Due|Certificate Expiring|General Follow-Up'),
(N'Comms.OutreachStatus',N'Open|In Progress|Completed|Deferred|Opted Out'),
(N'Comms.OutreachOutcome',N'Reached - Completed|Reached - Call Back Requested|No Answer - Voicemail Left|No Answer - No Voicemail|Line Disconnected|Wrong Number|Opted Out|Referred to Producer'),
(N'Comms.NextAction',N'Call Again Tomorrow|Call Again This Week|Send Email Follow-Up|Send SMS|Schedule Meeting|Assign to Producer|Remove from Queue'),
(N'Comms.TemplateCategory',N'Renewal|Claims|Billing / Payment|Policy Service|CAT / Emergency|Compliance|Marketing|Welcome / Onboarding|Internal / Staff'),
(N'Comms.Language',N'English|Spanish|Bilingual'),
(N'Comms.TemplateStatus',N'Active|Draft|Archived'),
(N'Comms.NotificationChannel',N'InApp|Email|SMS|Portal'),
(N'Comms.NotificationPriority',N'Low|Normal|High|Critical'),
(N'Comms.NotificationCategory',N'General|Communications|Appointments|Delivery Failure|Marketing|Compliance|System');

INSERT Platform.OperationalOption (TenantId,OptionGroupCode,OptionCode,DisplayName,SortOrder)
SELECT NULL,g.GroupCode,v.value,v.value,CONVERT(int,v.[key])+1
FROM @groups g CROSS APPLY OPENJSON(N'["'+REPLACE(STRING_ESCAPE(g.Labels,'json'),N'|',N'","')+N'"]') v
WHERE NOT EXISTS (SELECT 1 FROM Platform.OperationalOption o WITH (UPDLOCK,HOLDLOCK)
	WHERE o.TenantId IS NULL AND o.OptionGroupCode=g.GroupCode AND o.OptionCode=v.value);