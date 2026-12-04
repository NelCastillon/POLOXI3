SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;

DECLARE @BrokenSchema nvarchar(max) = N'{"type":"object","properties":{"businessName":{"type":["string","null"]},"transactionTypeCode":{"type":["string","null"]},"effectiveDate":{"type":["string","null"]},"state":{"type":["string","null"]},"email":{"type":["string","null"]},"phone":{"type":["string","null"]},"estimatedPremium":{"type":["number","null"]},"policyNumber":{"type":["string","null"]},"producerName":{"type":["string","null"]},"linesOfBusiness":{"type":"array","items":{"type":"string"}},"notes":{"type":["string","null"]},"unresolvedInstructions":{"type":"array","items":{"type":"string"}},"provenance":{"type":"array","items":{"type":"object","properties":{"field":{"type":"string"},"sourceQuote":{"type":"string"},"sourceDate":{"type":["string","null"]},"speaker":{"type":["string","null"]}}}}}';
DECLARE @RepairedSchema nvarchar(max) = @BrokenSchema + N'}';
IF ISJSON(@RepairedSchema) <> 1 THROW 51000, 'Chat intake schema repair is invalid.', 1;

UPDATE DMS.AiPromptDefinition
SET OutputSchemaJson = @RepairedSchema, ModifiedDateUtc = SYSUTCDATETIME()
WHERE TenantId IS NULL AND PromptCode = N'CHAT.SUBMISSION.INTAKE' AND VersionLabel = N'1.0'
  AND OutputSchemaJson COLLATE Latin1_General_100_BIN2 = @BrokenSchema COLLATE Latin1_General_100_BIN2;
