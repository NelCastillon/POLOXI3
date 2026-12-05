SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;

IF NOT EXISTS(SELECT 1 FROM DMS.AiPromptDefinition WHERE TenantId IS NULL AND PromptCode=N'CHAT.SUBMISSION.INTAKE' AND VersionLabel=N'1.2')
BEGIN
	DECLARE @Schema nvarchar(max), @Prompt nvarchar(max);
	SELECT TOP(1) @Schema=OutputSchemaJson,@Prompt=SystemPrompt FROM DMS.AiPromptDefinition
	WHERE TenantId IS NULL AND PromptCode=N'CHAT.SUBMISSION.INTAKE' AND VersionLabel=N'1.1' AND StatusCode=N'APPROVED';
	IF @Schema IS NULL OR ISJSON(@Schema)<>1 THROW 51000,'A valid chat intake 1.1 prompt is required.',1;
	SET @Schema=JSON_MODIFY(@Schema,'$.properties.newContact',JSON_QUERY(N'{"type":["object","null"],"properties":{"firstName":{"type":["string","null"]},"lastName":{"type":["string","null"]},"email":{"type":["string","null"]},"phone":{"type":["string","null"]},"jobTitle":{"type":["string","null"]}}}'));
	SET @Prompt=@Prompt+N' New account-linked contact creation is now supported as preview data, never immediate execution. Extract newContact when the user explicitly requests adding a contact, otherwise null. Capture firstName, lastName, email, phone and jobTitle only from explicit evidence. A clear two-part name such as Juan Sanchez can be represented as firstName Juan and lastName Sanchez; ambiguous or incomplete names require clarification with missing components null. Do not copy the insured account email or phone to the contact unless explicitly associated with that person. Keep unchanged insured, coverage and other draft facts when adding a contact. Record contact provenance. A representable contact request belongs in newContact, not notes or unresolvedInstructions. Remove the matching previously unresolved contact-add instruction only when fully represented; retain unsupported contact actions and conflicts. Never claim a contact was created: the user must review and approve the submission plan first.';
	INSERT DMS.AiPromptDefinition(AiPromptDefinitionId,TenantId,PromptCode,PromptCategoryCode,VersionLabel,SystemPrompt,OutputSchemaJson,StatusCode,ApprovedDateUtc,EffectiveFromUtc)
	VALUES(NEWID(),NULL,N'CHAT.SUBMISSION.INTAKE',N'EXTRACTION',N'1.2',@Prompt,@Schema,N'APPROVED',SYSUTCDATETIME(),SYSUTCDATETIME());
END;
