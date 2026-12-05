SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;
IF NOT EXISTS(SELECT 1 FROM DMS.AiPromptDefinition WHERE TenantId IS NULL AND PromptCode=N'CHAT.SUBMISSION.INTAKE' AND VersionLabel=N'1.4')
BEGIN
 DECLARE @Schema nvarchar(max),@Prompt nvarchar(max);
 SELECT @Schema=OutputSchemaJson,@Prompt=SystemPrompt FROM DMS.AiPromptDefinition WHERE TenantId IS NULL AND PromptCode=N'CHAT.SUBMISSION.INTAKE' AND VersionLabel=N'1.3' AND StatusCode=N'APPROVED';
 IF @Schema IS NULL OR ISJSON(@Schema)<>1 THROW 51000,'Approved chat prompt 1.3 is required.',1;
 SET @Schema=JSON_MODIFY(@Schema,'$.properties.csrName',JSON_QUERY(N'{"type":["string","null"]}'));
 SET @Schema=JSON_MODIFY(@Schema,'$.properties.followUpTasks',JSON_QUERY(N'{"type":"array","items":{"type":"object","properties":{"title":{"type":"string"},"description":{"type":["string","null"]},"priorityCode":{"type":"string"},"assignedToUserId":{"type":["string","null"]},"dueDate":{"type":["string","null"]},"sourceQuote":{"type":"string"}}}}'));
 SET @Prompt=@Prompt+N' Producer and CSR assignments are now supported typed draft actions. Put explicit producer name or email in producerName and CSR name or email in csrName, never notes; backend requires one exact active tenant user with the role and final approval. Follow-up task creation is supported in followUpTasks, never relationshipRequests or notes when fully represented. Capture title, description, explicitly supplied priority mapped only to configuredOptions TaskPriority codes, supplied assignee GUID or null, supplied dueDate including year or null, and verbatim sourceQuote. Missing priority must be empty so the backend asks for it, not invented. Names for task assignees must remain unresolved unless a verified identifier is supplied; never omit requested assignment silently. Do not duplicate fully represented task or producer/CSR requests in unresolvedInstructions. Remove previous matching blockers only when completely represented. Other relationshipRequests still require their own authorized handlers. No writes during analysis; all tasks and assignments are created with final submission approval.';
 INSERT DMS.AiPromptDefinition(AiPromptDefinitionId,TenantId,PromptCode,PromptCategoryCode,VersionLabel,SystemPrompt,OutputSchemaJson,StatusCode,ApprovedDateUtc,EffectiveFromUtc)
 VALUES(NEWID(),NULL,N'CHAT.SUBMISSION.INTAKE',N'EXTRACTION',N'1.4',@Prompt,@Schema,N'APPROVED',SYSUTCDATETIME(),SYSUTCDATETIME());
END;
