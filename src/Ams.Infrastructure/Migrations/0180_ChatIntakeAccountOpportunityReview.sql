SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF NOT EXISTS(SELECT 1 FROM DMS.AiPromptDefinition WHERE TenantId IS NULL AND PromptCode=N'CHAT.SUBMISSION.INTAKE' AND VersionLabel=N'1.6')
BEGIN
 DECLARE @Schema nvarchar(max), @Prompt nvarchar(max);
 SELECT @Schema=OutputSchemaJson,@Prompt=SystemPrompt FROM DMS.AiPromptDefinition WHERE TenantId IS NULL AND PromptCode=N'CHAT.SUBMISSION.INTAKE' AND VersionLabel=N'1.5' AND StatusCode=N'APPROVED';
 IF @Schema IS NULL OR ISJSON(@Schema)<>1 THROW 51000,'Approved chat prompt 1.5 is required.',1;
 SET @Schema=JSON_MODIFY(@Schema,'$.properties.opportunityName',JSON_QUERY(N'{"type":["string","null"]}'));
 SET @Schema=JSON_MODIFY(@Schema,'$.properties.createNewAccount',JSON_QUERY(N'{"type":["boolean","null"]}'));
 SET @Schema=JSON_MODIFY(@Schema,'$.properties.createNewOpportunity',JSON_QUERY(N'{"type":["boolean","null"]}'));
 SET @Prompt=@Prompt+N' Account and opportunity review is supported directly in chat, using the SAME reviewed creation pipeline as inline fields. Extract supplied account name into businessName, account email into email, account phone into phone (maximum 30 characters), and explicitly supplied opportunity name into opportunityName (maximum 200 characters). Preserve all other draft facts. For explicit user instructions to create a new account or opportunity, set createNewAccount or createNewOpportunity true. These are review choices, NOT permission to create immediately; final approval is always required. For an explicit cancellation of a new-record choice set its field false. Otherwise return null for these choice fields: do not infer approval from conditional instructions such as find an existing account and create only if none exists. A new account necessarily requires a new opportunity. Fully represented account/opportunity lookup instructions and explicit new-record choices are supported built-in capabilities, not unresolvedInstructions or generic relationshipRequests. Remove earlier unresolved account/opportunity instructions only when now fully represented by facts and current explicit choices; preserve every unrelated unresolved requirement. Missing insured, coverage, effective date, risk state or transaction still requires clarification/backend validation. Do not invent IDs, contact details, premium or operational data. Opportunity name applies only to a new opportunity, never renames an existing record.';
 INSERT DMS.AiPromptDefinition(AiPromptDefinitionId,TenantId,PromptCode,PromptCategoryCode,VersionLabel,SystemPrompt,OutputSchemaJson,StatusCode,ApprovedDateUtc,EffectiveFromUtc)
 VALUES(NEWID(),NULL,N'CHAT.SUBMISSION.INTAKE',N'EXTRACTION',N'1.6',@Prompt,@Schema,N'APPROVED',SYSUTCDATETIME(),SYSUTCDATETIME());
END;
