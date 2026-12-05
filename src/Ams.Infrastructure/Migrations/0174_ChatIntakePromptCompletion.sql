SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;

IF NOT EXISTS (SELECT 1 FROM DMS.AiPromptDefinition WHERE TenantId IS NULL AND PromptCode=N'CHAT.SUBMISSION.INTAKE' AND VersionLabel=N'1.1')
BEGIN
	DECLARE @Schema nvarchar(max), @Prompt nvarchar(max);
	SELECT TOP(1) @Schema=OutputSchemaJson, @Prompt=SystemPrompt
	FROM DMS.AiPromptDefinition
	WHERE TenantId IS NULL AND PromptCode=N'CHAT.SUBMISSION.INTAKE' AND VersionLabel=N'1.0' AND StatusCode=N'APPROVED';
	IF @Schema IS NULL OR ISJSON(@Schema)<>1 THROW 51000,'A valid approved chat intake base schema is required.',1;
	SET @Schema=JSON_MODIFY(@Schema,'$.properties.accountNumber',JSON_QUERY(N'{"type":["string","null"]}'));
	SET @Prompt=@Prompt+N' Also extract accountNumber (the explicitly supplied agency account number, or null). Account number and policy number are different identifiers; never put an account number in businessName. Requests to show/list/find eligible opportunities, check possible duplicate submissions, prepare a preview, ask for confirmation, or avoid market contact are supported intake capabilities and safeguards, not unresolvedInstructions. The backend always checks candidates and duplicates; never claim the model performed those searches or chose a record. Keep actual unsupported policy carry-forward, risk changes, producer assignment, external actions and conflicting instructions in unresolvedInstructions. Re-evaluate previous unresolvedInstructions when a correction or supported-capability request clarifies them, without removing unsupported operations. Retain unchanged facts when the user corrects a single field.';
	INSERT DMS.AiPromptDefinition(AiPromptDefinitionId,TenantId,PromptCode,PromptCategoryCode,VersionLabel,SystemPrompt,OutputSchemaJson,StatusCode,ApprovedDateUtc,EffectiveFromUtc)
	VALUES(NEWID(),NULL,N'CHAT.SUBMISSION.INTAKE',N'EXTRACTION',N'1.1',@Prompt,@Schema,N'APPROVED',SYSUTCDATETIME(),SYSUTCDATETIME());
END;
