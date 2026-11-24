SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @Pack UNIQUEIDENTIFIER=(SELECT DecisionDomainPackId FROM POLOXI.Legal_DecisionDomainPack WHERE PackCode=N'REAL_PROPERTY' AND TenantId IS NULL AND IsDeleted=0);
IF @Pack IS NULL THROW 51020,'Real Property pack is required before document configuration.',1;
INSERT POLOXI.Legal_DecisionDomainPackDocumentType(DecisionDomainPackId,DocumentTypeCode,Name,Description,SortOrder,TenantId)
SELECT @Pack,s.Code,s.Name,s.Description,s.SortOrder,NULL
FROM (VALUES
 (N'RP_LEASE',N'Residential or commercial lease',N'Lease terms, amendments and occupancy agreements; classification does not verify authenticity.',10),
 (N'RP_RENT_LEDGER',N'Rent ledger',N'Rent charges, receipts, credits and disputed balances.',20),
 (N'RP_PAYMENT_RECORD',N'Payment record',N'Payment receipts or transaction records; independently reconcile authenticity and ledger credits.',30),
 (N'RP_TENANCY_NOTICE',N'Tenancy notice',N'Notices and demands; service, amount and statutory sufficiency require separate review.',40),
 (N'RP_SERVICE_ACCOUNT',N'Notice service account',N'Service narratives, declarations and mailing records; not automatic proof of legally sufficient service.',50),
 (N'RP_REPAIR_COMMUNICATION',N'Repair and habitability communication',N'Repair requests, responses and condition reports; allegations remain unverified.',60)
) s(Code,Name,Description,SortOrder)
WHERE NOT EXISTS(SELECT 1 FROM POLOXI.Legal_DecisionDomainPackDocumentType d WHERE d.DecisionDomainPackId=@Pack AND d.DocumentTypeCode=s.Code AND d.TenantId IS NULL AND d.IsDeleted=0);
COMMIT TRANSACTION;
