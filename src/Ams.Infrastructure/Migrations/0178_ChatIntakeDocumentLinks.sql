SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;
IF NOT EXISTS(SELECT 1 FROM DMS.AiPromptDefinition WHERE TenantId IS NULL AND PromptCode=N'CHAT.SUBMISSION.INTAKE' AND VersionLabel=N'1.5')
BEGIN
 DECLARE @Schema nvarchar(max),@Prompt nvarchar(max);
 SELECT @Schema=OutputSchemaJson,@Prompt=SystemPrompt FROM DMS.AiPromptDefinition WHERE TenantId IS NULL AND PromptCode=N'CHAT.SUBMISSION.INTAKE' AND VersionLabel=N'1.4' AND StatusCode=N'APPROVED';
 IF @Schema IS NULL OR ISJSON(@Schema)<>1 THROW 51000,'Approved chat prompt 1.4 is required.',1;
 SET @Schema=JSON_MODIFY(@Schema,'$.properties.documentIds',JSON_QUERY(N'{"type":"array","items":{"type":"string"}}'));
 SET @Prompt=@Prompt+N' Existing document attachment is now supported in documentIds using explicitly supplied verified document GUIDs only. Do not invent IDs or resolve a filename to a GUID yourself; an unnamed or filename-only request remains unresolved pending verified identity. Backend permits only unlinked documents uploaded by the authenticated user in the current tenant with a current CLEAN malware scan. Existing record document links must not be moved or detached. No new uploads, copying, downloading or sharing occur through this action. Fully represented attachment requests use documentIds, not notes or relationshipRequests. Preserve other draft facts and unresolved operations. Reviewed document names are shown before final approval, and linking occurs atomically with submission creation.';
 INSERT DMS.AiPromptDefinition(AiPromptDefinitionId,TenantId,PromptCode,PromptCategoryCode,VersionLabel,SystemPrompt,OutputSchemaJson,StatusCode,ApprovedDateUtc,EffectiveFromUtc)
 VALUES(NEWID(),NULL,N'CHAT.SUBMISSION.INTAKE',N'EXTRACTION',N'1.5',@Prompt,@Schema,N'APPROVED',SYSUTCDATETIME(),SYSUTCDATETIME());
END;
